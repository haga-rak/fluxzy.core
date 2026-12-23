// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.CommandLine.IO;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Fluxzy.Rules;
using Fluxzy.Validators;

namespace Fluxzy.Cli.Commands
{
    /// <summary>
    /// Applies the rule file to a running proxy each time it changes. A file that does not
    /// parse leaves the current rules in place.
    /// </summary>
    internal sealed class RuleFileWatcher : IAsyncDisposable
    {
        private readonly Proxy _proxy;
        private readonly FileInfo _ruleFile;
        private readonly Func<IEnumerable<Rule>> _optionRules;
        private readonly IStandardStreamWriter _status;
        private readonly IStandardStreamWriter _diagnostic;
        private readonly FileChangeWatcher _watcher;

        private string _appliedContent;

        /// <param name="optionRules">
        /// The rules that come from command line options. They are not in the file, and stay
        /// ahead of its rules each time it is applied.
        /// </param>
        public RuleFileWatcher(
            Proxy proxy, FileInfo ruleFile, string appliedContent, Func<IEnumerable<Rule>> optionRules,
            IStandardStreamWriter status, IStandardStreamWriter diagnostic)
        {
            _proxy = proxy;
            _ruleFile = ruleFile;
            _appliedContent = appliedContent;
            _optionRules = optionRules;
            _status = status;
            _diagnostic = diagnostic;
            _watcher = new FileChangeWatcher(ruleFile, Reload);
        }

        /// <summary>
        /// The rules of a rule file content, an empty list when it declares none
        /// </summary>
        /// <exception cref="ArgumentException">The content is not a valid rule file</exception>
        public static List<Rule> Parse(string ruleContent)
        {
            var ruleSet = new RuleConfigParser().TryGetRuleSetFromYaml(ruleContent, out var errors);

            if (ruleSet == null && errors!.Any()) {
                throw new ArgumentException(string.Join("\r\n", errors!.Select(s => s.Message)));
            }

            return ruleSet == null
                ? new List<Rule>()
                : ruleSet.Rules.SelectMany(s => s.GetAllRules()).ToList();
        }

        private void Reload()
        {
            try {
                var content = File.ReadAllText(_ruleFile.FullName);

                if (content == _appliedContent) {
                    return;
                }

                var rules = Parse(content);

                _proxy.UpdateRules(_optionRules().Concat(rules));
                _appliedContent = content;

                _status.WriteLine($"Rules reloaded from {_ruleFile.Name} ({rules.Count} rule(s))");

                foreach (var message in UnsetEnvironmentVariableValidator.Check(rules)) {
                    _diagnostic.WriteLine(
                        $"[{ValidationRuleLevel.Warning} {nameof(UnsetEnvironmentVariableValidator)}] {message}");
                }
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException
                                           or RuleInitializationException) {
                _diagnostic.WriteLine($"Rule file not reloaded, the previous rules are kept : {ex.Message}");
            }
        }

        public ValueTask DisposeAsync()
        {
            return _watcher.DisposeAsync();
        }
    }
}
