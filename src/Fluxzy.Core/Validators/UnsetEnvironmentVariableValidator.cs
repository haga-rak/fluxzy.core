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
        private const string EnvironmentPrefix = "env.";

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

            var parser = new RuleConfigParser();
            var actionsByName = new Dictionary<string, List<string>>(StringComparer.Ordinal);

            foreach (var rule in ruleList) {
                string yaml;

                try {
                    // The YAML of a rule holds every text it is configured with, the ones of its filter included
                    yaml = parser.GetYamlFromRule(rule);
                }
                catch (Exception) {
                    // A rule built in code that has no YAML form is not the business of this check
                    continue;
                }

                foreach (var variableName in VariableContext.GetVariableNames(yaml).Distinct()) {
                    if (!variableName.StartsWith(EnvironmentPrefix, StringComparison.Ordinal)
                        || variableName.Length == EnvironmentPrefix.Length)
                        continue;

                    if (namesSetByRules.Contains(variableName))
                        continue;

                    var name = variableName.Substring(EnvironmentPrefix.Length);

                    if (knownNames.Contains(name))
                        continue;

                    if (!actionsByName.TryGetValue(name, out var actions))
                        actionsByName[name] = actions = new List<string>();

                    var actionName = rule.Action.GetType().Name;

                    if (!actions.Contains(actionName))
                        actions.Add(actionName);
                }
            }

            var messages = new List<string>();

            foreach (var (name, actions) in actionsByName) {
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
