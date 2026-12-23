// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Linq;
using Fluxzy.Rules;
using Fluxzy.Rules.Actions;

namespace Fluxzy.Validators
{
    /// <summary>
    ///     Warns about the <c>${env.NAME}</c> of a rule whose environment variable is not set. Such a
    ///     variable is replaced by an empty text when the rule runs: a header leaves without its value,
    ///     and nothing else tells that the name is misspelled or that the variable was not exported.
    /// </summary>
    internal class UnsetEnvironmentVariableValidator : ISettingAnalyzer
    {
        private const string EnvironmentPrefix = RuleEnvironmentVariables.Prefix;

        public IEnumerable<ValidationResult> Validate(FluxzySetting setting)
        {
            foreach (var message in Check(setting.AlterationRules)) {
                yield return new ValidationResult(ValidationRuleLevel.Warning, message, GetType().Name);
            }
        }

        /// <summary>
        ///     One message per environment variable that the rules refer to and that is not set
        /// </summary>
        internal static IReadOnlyList<string> Check(IEnumerable<Rule> rules)
        {
            var ruleList = rules.ToList();

            // The names are compared as VariableContext does when a rule runs: with their case
            var environmentNames = Environment.GetEnvironmentVariables().Keys.Cast<object>()
                                              .Select(k => k.ToString()!)
                                              .ToList();

            var knownNames = new HashSet<string>(environmentNames, StringComparer.Ordinal);

            // A variable that a rule sets under the name of an environment variable takes its place
            var namesSetByRules = new HashSet<string>(
                ruleList.Select(r => r.Action).OfType<SetVariableAction>().Select(a => a.Name),
                StringComparer.Ordinal);

            var messages = new List<string>();

            foreach (var (name, actions) in RuleEnvironmentVariables.ReadBy(ruleList)) {
                if (knownNames.Contains(name) || namesSetByRules.Contains(EnvironmentPrefix + name))
                    continue;

                var message =
                    $"The environment variable `{name}` is not set: `${{{EnvironmentPrefix}{name}}}` is replaced by " +
                    $"an empty text (rule with {string.Join(", ", actions)})";

                var sameNameOtherCase = environmentNames.FirstOrDefault(
                    n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));

                if (sameNameOtherCase != null)
                    message += $". `{sameNameOtherCase}` is set: the name of a variable is case sensitive";

                messages.Add(message);
            }

            return messages;
        }
    }
}
