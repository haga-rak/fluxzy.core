// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.CommandLine.IO;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Rules;

namespace Fluxzy.Cli.Commands
{
    /// <summary>
    /// Applies the rule file to a running proxy each time it changes. A file that does not
    /// parse leaves the current rules in place.
    /// </summary>
    internal sealed class RuleFileWatcher : IAsyncDisposable
    {
        private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(200);

        private readonly Proxy _proxy;
        private readonly FileInfo _ruleFile;
        private readonly IStandardStreamWriter _status;
        private readonly IStandardStreamWriter _diagnostic;
        private readonly CancellationTokenSource _loopSource = new();
        private readonly Task _loop;

        private string _appliedContent;

        public RuleFileWatcher(
            Proxy proxy, FileInfo ruleFile, string appliedContent,
            IStandardStreamWriter status, IStandardStreamWriter diagnostic)
        {
            _proxy = proxy;
            _ruleFile = ruleFile;
            _appliedContent = appliedContent;
            _status = status;
            _diagnostic = diagnostic;
            _loop = Task.Run(Loop);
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

        private (DateTime LastWrite, long Length)? ReadStamp()
        {
            _ruleFile.Refresh();

            return _ruleFile.Exists ? (_ruleFile.LastWriteTimeUtc, _ruleFile.Length) : null;
        }

        private async Task Loop()
        {
            var token = _loopSource.Token;
            var handledStamp = ReadStamp();
            var previousStamp = handledStamp;

            try {
                while (true) {
                    await Task.Delay(PollInterval, token);

                    var stamp = ReadStamp();

                    // An editor may truncate then write: wait until two readings agree before
                    // taking the file. A file that is gone keeps the current rules.
                    var settled = stamp != null && stamp == previousStamp;

                    previousStamp = stamp;

                    if (!settled || stamp == handledStamp) {
                        continue;
                    }

                    handledStamp = stamp;
                    Reload();
                }
            }
            catch (OperationCanceledException) {
            }
        }

        private void Reload()
        {
            try {
                var content = File.ReadAllText(_ruleFile.FullName);

                if (content == _appliedContent) {
                    return;
                }

                var rules = Parse(content);

                _proxy.UpdateRules(rules);
                _appliedContent = content;

                _status.WriteLine($"Rules reloaded from {_ruleFile.Name} ({rules.Count} rule(s))");
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException
                                           or RuleInitializationException) {
                _diagnostic.WriteLine($"Rule file not reloaded, the previous rules are kept : {ex.Message}");
            }
        }

        public async ValueTask DisposeAsync()
        {
            _loopSource.Cancel();

            await _loop;

            _loopSource.Dispose();
        }
    }
}
