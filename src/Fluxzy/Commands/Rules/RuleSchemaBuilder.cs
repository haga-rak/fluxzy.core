// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Fluxzy.Misc.Converters;
using Fluxzy.Rules.Documentation;
using Fluxzy.Rules.Filters;

namespace Fluxzy.Cli.Commands.Rules
{
    /// <summary>
    /// A JSON schema (draft-07) of the rule file, for editors and for checks made before
    /// handing a file to fluxzy. It names every filter and action with their described
    /// properties. Properties that are not described are accepted.
    /// </summary>
    internal static class RuleSchemaBuilder
    {
        public static JsonObject Build(IReadOnlyList<RuleCatalogEntry> entries)
        {
            var filters = entries.Where(e => e.Kind == RuleCatalog.FilterKind).ToList();
            var actions = entries.Where(e => e.Kind == RuleCatalog.ActionKind).ToList();

            var definitions = new JsonObject {
                ["rule"] = new JsonObject {
                    ["type"] = "object",
                    ["required"] = new JsonArray("filter"),
                    ["properties"] = new JsonObject {
                        ["name"] = new JsonObject { ["type"] = "string" },
                        ["filter"] = Reference("filter"),
                        ["action"] = Reference("action"),
                        ["actions"] = new JsonObject {
                            ["type"] = "array",
                            ["items"] = Reference("action")
                        }
                    }
                },
                ["filter"] = OneOf(filters, UndocumentedFilters),
                ["action"] = OneOf(actions, UndocumentedActions)
            };

            AddUndocumented(definitions, UndocumentedFilters, typeof(Filter), filters);
            AddUndocumented(definitions, UndocumentedActions, typeof(Fluxzy.Rules.Action), actions);

            foreach (var entry in entries) {
                definitions[entry.Name] = CreateDefinition(entry);
            }

            return new JsonObject {
                ["$schema"] = "http://json-schema.org/draft-07/schema#",
                ["title"] = "Fluxzy rule file",
                ["type"] = "object",
                ["required"] = new JsonArray("rules"),
                ["properties"] = new JsonObject {
                    ["rules"] = new JsonObject {
                        ["type"] = "array",
                        ["minItems"] = 1,
                        ["items"] = Reference("rule")
                    }
                },
                ["definitions"] = definitions
            };
        }

        private static JsonObject Reference(string name)
        {
            return new JsonObject { ["$ref"] = $"#/definitions/{name}" };
        }

        private const string UndocumentedFilters = "undocumentedFilter";

        private const string UndocumentedActions = "undocumentedAction";

        private static JsonObject OneOf(IEnumerable<RuleCatalogEntry> entries, string undocumented)
        {
            return new JsonObject {
                ["oneOf"] = new JsonArray(entries.Select(e => (JsonNode) Reference(e.Name))
                                                 .Append(Reference(undocumented))
                                                 .ToArray())
            };
        }

        /// <summary>
        /// fluxzy reads every filter and action type, a few of which are not described.
        /// The schema must not refuse what fluxzy accepts.
        /// </summary>
        private static void AddUndocumented(
            JsonObject definitions, string name, Type baseType, IReadOnlyCollection<RuleCatalogEntry> documented)
        {
            var documentedTypes = documented.Select(e => e.Type).ToHashSet();

            var names = PolymorphicTypeResolver.GetMap(baseType).Values
                                               .Where(t => !documentedTypes.Contains(t))
                                               .Select(t => t.Name)
                                               .OrderBy(n => n, StringComparer.Ordinal)
                                               .ToList();

            definitions[name] = new JsonObject {
                ["type"] = "object",
                ["required"] = new JsonArray("typeKind"),
                ["properties"] = new JsonObject {
                    ["typeKind"] = names.Count == 0
                        ? new JsonObject { ["not"] = new JsonObject() }
                        : new JsonObject {
                            ["type"] = "string",
                            ["pattern"] = $"^({string.Join("|", names.Select(n => TypeKindPattern(n, baseType.Name)))})$"
                        }
                }
            };
        }

        /// <summary>
        /// typeKind is read whatever its case, and its Filter or Action suffix can be left out
        /// </summary>
        private static string TypeKindPattern(string typeName, string suffix)
        {
            return typeName.EndsWith(suffix, StringComparison.Ordinal) && typeName.Length > suffix.Length
                ? $"{AnyCase(typeName[..^suffix.Length])}({AnyCase(suffix)})?"
                : AnyCase(typeName);
        }

        private static string AnyCase(string value)
        {
            return string.Concat(value.Select(c => char.IsLetter(c)
                ? $"[{char.ToUpperInvariant(c)}{char.ToLowerInvariant(c)}]"
                : Regex.Escape(c.ToString())));
        }

        private static JsonObject CreateDefinition(RuleCatalogEntry entry)
        {
            var properties = new JsonObject {
                ["typeKind"] = new JsonObject {
                    ["type"] = "string",
                    ["pattern"] = "^" + TypeKindPattern(entry.Type.Name,
                        entry.Kind == RuleCatalog.FilterKind ? nameof(Filter) : nameof(Fluxzy.Rules.Action)) + "$"
                }
            };

            foreach (var property in entry.Properties) {
                AddProperty(properties, property.Name.Split('.'), property);
            }

            return new JsonObject {
                ["type"] = "object",
                ["description"] = RuleCommandBuilder.PlainDescription(entry.Description),
                ["required"] = new JsonArray("typeKind"),
                ["properties"] = properties
            };
        }

        /// <summary>
        /// A property named "response.body.text" belongs to nested objects
        /// </summary>
        private static void AddProperty(JsonObject properties, string[] path, RuleCatalogProperty property)
        {
            for (var i = 0; i < path.Length - 1; i++) {
                if (properties[path[i]] is not JsonObject parent || parent["properties"] is not JsonObject) {
                    parent = new JsonObject {
                        ["type"] = "object",
                        ["properties"] = new JsonObject()
                    };

                    properties[path[i]] = parent;
                }

                properties = (JsonObject) parent["properties"]!;
            }

            properties[path[^1]] = CreatePropertySchema(property);
        }

        private static JsonObject CreatePropertySchema(RuleCatalogProperty property)
        {
            var schema = new JsonObject {
                ["description"] = RuleCommandBuilder.PlainDescription(property.Description)
            };

            var type = RuleCommandBuilder.PlainType(property.Type);

            if (type == "boolean") {
                schema["type"] = "boolean";
            }
            else if (type is "int32" or "int64" or "integer") {
                schema["type"] = "integer";
            }
            else if (type == "string") {
                // A YAML scalar such as 404 or true is read as text by fluxzy
                schema["type"] = new JsonArray("string", "number", "boolean");
            }
            else if (type == "array of filters") {
                schema["type"] = "array";
                schema["items"] = Reference("filter");
            }
            else if (type.Contains(" | ")) {
                var values = type.Split(" | ", StringSplitOptions.TrimEntries);

                // Enum values are read whatever their case
                schema["type"] = "string";
                schema["pattern"] = $"^({string.Join("|", values.Select(AnyCase))})$";
            }

            // Any other type (lists, nullable values) is left open

            return schema;
        }
    }
}
