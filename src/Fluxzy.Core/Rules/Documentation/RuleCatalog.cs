// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Fluxzy.Utils;

namespace Fluxzy.Rules.Documentation
{
    /// <summary>
    /// The filters and actions that a rule file can use, with what describes them
    /// </summary>
    internal static class RuleCatalog
    {
        public const string FilterKind = "filter";

        public const string ActionKind = "action";

        public static IReadOnlyList<Type> GetFilterTypes()
        {
            return typeof(Filter).Assembly.GetTypes()
                                 .Where(t =>
                                     t.IsSubclassOf(typeof(Filter)) &&
                                     t.GetCustomAttribute<FilterMetaDataAttribute>()?.NotSelectable == false)
                                 .ToList();
        }

        public static IReadOnlyList<Type> GetActionTypes()
        {
            return typeof(Action).Assembly.GetTypes()
                                 .Where(t =>
                                     t.IsSubclassOf(typeof(Action)) &&
                                     t.GetCustomAttribute<ActionMetadataAttribute>() != null)
                                 .ToList();
        }

        /// <summary>
        /// Every filter then every action, each group ordered by name
        /// </summary>
        public static IReadOnlyList<RuleCatalogEntry> GetEntries()
        {
            var provider = new DescriptionLineProvider();
            var parser = new RuleConfigParser();

            var filters = GetFilterTypes().Select(t => CreateFilterEntry(t, provider, parser));
            var actions = GetActionTypes().Select(t => CreateActionEntry(t, provider, parser));

            return filters.OrderBy(e => e.Name, StringComparer.Ordinal)
                          .Concat(actions.OrderBy(e => e.Name, StringComparer.Ordinal))
                          .ToList();
        }

        private static RuleCatalogEntry CreateFilterEntry(
            Type type, DescriptionLineProvider provider, RuleConfigParser parser)
        {
            var instance = ReflectionHelper.GetForcedInstance<Filter>(type);

            return new RuleCatalogEntry(FilterKind, type.Name.ToCamelCase(), type,
                instance.FilterScope.ToString().ToCamelCase(),
                type.GetCustomAttribute<FilterMetaDataAttribute>(true)?.LongDescription ?? string.Empty,
                provider.EnumerateFilterDescriptions(type)
                        .Select(l => new RuleCatalogProperty(l.PropertyName, l.Type, l.Description, l.DefaultValue))
                        .ToList(),
                instance.GetExamples()
                        .Select(e => new RuleCatalogExample(e.Description,
                            parser.GetYamlFromRuleSet(new RuleSet(
                                new Rule(new ApplyCommentAction("filter was applied"), e.Filter)))))
                        .ToList());
        }

        private static RuleCatalogEntry CreateActionEntry(
            Type type, DescriptionLineProvider provider, RuleConfigParser parser)
        {
            var instance = ReflectionHelper.GetForcedInstance<Action>(type);

            return new RuleCatalogEntry(ActionKind, type.Name.ToCamelCase(), type,
                instance.ActionScope.ToString().ToCamelCase(),
                type.GetCustomAttribute<ActionMetadataAttribute>(true)?.LongDescription ?? string.Empty,
                provider.EnumerateActionDescriptions(type)
                        .Select(l => new RuleCatalogProperty(l.PropertyName, l.Type, l.Description, l.DefaultValue))
                        .ToList(),
                instance.GetExamples()
                        .Select(e => new RuleCatalogExample(e.Description,
                            parser.GetYamlFromRuleSet(new RuleSet(new Rule(e.Action, AnyFilter.Default)))))
                        .ToList());
        }
    }

    internal class RuleCatalogEntry
    {
        public RuleCatalogEntry(
            string kind, string name, Type type, string scope, string description,
            IReadOnlyList<RuleCatalogProperty> properties, IReadOnlyList<RuleCatalogExample> examples)
        {
            Kind = kind;
            Name = name;
            Type = type;
            Scope = scope;
            Description = description;
            Properties = properties;
            Examples = examples;
        }

        /// <summary>filter or action</summary>
        public string Kind { get; }

        /// <summary>The value of typeKind in a rule file</summary>
        public string Name { get; }

        public Type Type { get; }

        /// <summary>When the filter is evaluated, or the action applied</summary>
        public string Scope { get; }

        public string Description { get; }

        public IReadOnlyList<RuleCatalogProperty> Properties { get; }

        public IReadOnlyList<RuleCatalogExample> Examples { get; }
    }

    internal class RuleCatalogProperty
    {
        public RuleCatalogProperty(string name, string type, string description, string defaultValue)
        {
            Name = name;
            Type = type;
            Description = description;
            DefaultValue = defaultValue;
        }

        public string Name { get; }

        public string Type { get; }

        public string Description { get; }

        public string DefaultValue { get; }
    }

    internal class RuleCatalogExample
    {
        public RuleCatalogExample(string description, string yaml)
        {
            Description = description;
            Yaml = yaml;
        }

        public string Description { get; }

        /// <summary>A complete rule file</summary>
        public string Yaml { get; }
    }
}
