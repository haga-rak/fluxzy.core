// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Linq;

namespace Fluxzy.Rules
{
    /// <summary>
    ///     The environment variables that rules read with <c>${env.NAME}</c>
    /// </summary>
    internal static class RuleEnvironmentVariables
    {
        internal const string Prefix = "env.";

        /// <summary>
        ///     The name of each environment variable that the rules read, without the <c>env.</c> prefix and
        ///     with the case of the rule, and the types of the actions of the rules that read it
        /// </summary>
        public static IReadOnlyDictionary<string, IReadOnlyList<string>> ReadBy(IEnumerable<Rule> rules)
        {
            var parser = new RuleConfigParser();
            var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

            foreach (var rule in rules) {
                string yaml;

                try {
                    // The YAML of a rule holds every text it is configured with, the ones of its filter included
                    yaml = parser.GetYamlFromRule(rule);
                }
                catch (Exception) {
                    // A rule built in code that has no YAML form is left out
                    continue;
                }

                foreach (var variableName in VariableContext.GetVariableNames(yaml).Distinct()) {
                    if (!variableName.StartsWith(Prefix, StringComparison.Ordinal)
                        || variableName.Length == Prefix.Length)
                        continue;

                    var name = variableName.Substring(Prefix.Length);

                    if (!result.TryGetValue(name, out var actions))
                        result[name] = actions = new List<string>();

                    var actionName = rule.Action.GetType().Name;

                    if (!actions.Contains(actionName))
                        ((List<string>) actions).Add(actionName);
                }
            }

            return result;
        }
    }
}
