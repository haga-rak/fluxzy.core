// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.IO;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Fluxzy.Cli.Commands.Dissects.Json;
using Fluxzy.Core;
using Fluxzy.Core.ClientHello;
using Fluxzy.Readers;
using Fluxzy.Rules;
using Fluxzy.Rules.Documentation;
using Fluxzy.Rules.Filters;

namespace Fluxzy.Cli.Commands.Rules
{
    /// <summary>
    /// fluxzy rule: what a rule file can hold, and whether a given one is right
    /// </summary>
    public class RuleCommandBuilder
    {
        public Command Build()
        {
            var command = new Command("rule", "List the filters and actions of rule files, check a rule file");

            command.AddCommand(BuildListCommand());
            command.AddCommand(BuildDescribeCommand());
            command.AddCommand(BuildValidateCommand());
            command.AddCommand(BuildTestCommand());
            command.AddCommand(BuildSchemaCommand());

            return command;
        }

        private static Option<bool> CreateJsonOption()
        {
            return new Option<bool>(new[] { "--json", "-j" }, () => false, "Output as JSON");
        }

        private static Command BuildListCommand()
        {
            var command = new Command("list", "List the filters and actions that a rule file can use");

            var filtersOption = new Option<bool>("--filters", () => false, "List the filters only");
            var actionsOption = new Option<bool>("--actions", () => false, "List the actions only");

            var searchOption = new Option<string?>(
                "--search", "Keep the entries whose name or description contains this text");

            var jsonOption = CreateJsonOption();

            command.AddOption(filtersOption);
            command.AddOption(actionsOption);
            command.AddOption(searchOption);
            command.AddOption(jsonOption);

            command.SetHandler((filtersOnly, actionsOnly, search, json, console) => {
                var entries = RuleCatalog.GetEntries().Where(e =>
                    filtersOnly == actionsOnly
                    || (filtersOnly && e.Kind == RuleCatalog.FilterKind)
                    || (actionsOnly && e.Kind == RuleCatalog.ActionKind));

                if (search != null) {
                    entries = entries.Where(e =>
                        e.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                        || e.Description.Contains(search, StringComparison.OrdinalIgnoreCase));
                }

                var list = entries.ToList();

                if (json) {
                    console.Out.Write(JsonSerializer.Serialize(
                        list.Select(e => new {
                            e.Kind,
                            e.Name,
                            e.Scope,
                            Description = PlainDescription(e.Description)
                        }), DissectJsonOptions.Indented) + "\n");

                    return;
                }

                var nameWidth = list.Count == 0 ? 0 : list.Max(e => e.Name.Length);

                foreach (var entry in list) {
                    console.Out.Write(
                        $"{entry.Kind,-6}  {entry.Name.PadRight(nameWidth)}  {FirstSentence(entry.Description)}\n");
                }
            }, filtersOption, actionsOption, searchOption, jsonOption, new ConsoleBinder());

            return command;
        }

        private static Command BuildDescribeCommand()
        {
            var command = new Command("describe",
                "Describe a filter or an action: what it does, its properties and examples of rule files");

            var nameArgument = new Argument<string>(
                "name", "Name of the filter or action as in typeKind, case insensitive. Example: hostFilter");

            var jsonOption = CreateJsonOption();

            command.AddArgument(nameArgument);
            command.AddOption(jsonOption);

            command.SetHandler((name, json, console) => {
                var entries = RuleCatalog.GetEntries();
                var entry = entries.FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

                if (entry == null) {
                    var close = entries.Where(e => e.Name.Contains(name, StringComparison.OrdinalIgnoreCase))
                                       .Select(e => e.Name)
                                       .Take(10)
                                       .ToList();

                    throw new ArgumentException(
                        $"No filter or action named `{name}`." +
                        (close.Count == 0
                            ? " Run `fluxzy rule list` to see them all."
                            : $" Did you mean: {string.Join(", ", close)}?"));
                }

                if (json) {
                    console.Out.Write(JsonSerializer.Serialize(new {
                        entry.Kind,
                        entry.Name,
                        entry.Scope,
                        Description = PlainDescription(entry.Description),
                        Properties = entry.Properties.Select(p => new {
                            p.Name,
                            Type = PlainType(p.Type),
                            Description = PlainDescription(p.Description),
                            DefaultValue = p.DefaultValue == "*null*" ? null : p.DefaultValue
                        }),
                        Examples = entry.Examples.Select(e => new {
                            Description = PlainDescription(e.Description),
                            e.Yaml
                        })
                    }, DissectJsonOptions.Indented) + "\n");

                    return;
                }

                console.Out.Write(ToText(entry));
            }, nameArgument, jsonOption, new ConsoleBinder());

            return command;
        }

        /// <summary>
        /// The property types are written for a markdown table
        /// </summary>
        internal static string PlainType(string type)
        {
            return type.Replace(" \\| ", " | ");
        }

        /// <summary>
        /// The descriptions carry a few tags meant for the web documentation. A tag that is part
        /// of the text, as in "after the &lt;head&gt; tag", is left alone.
        /// </summary>
        internal static string PlainDescription(string description)
        {
            return DocumentationTag.Replace(description.Replace("<br/>", "\n"), string.Empty).Trim();
        }

        private static readonly Regex DocumentationTag =
            new("</?(b|strong|goto)>", RegexOptions.IgnoreCase);

        private static string FirstSentence(string description)
        {
            var line = PlainDescription(description).Split('\n')[0].Trim();
            var end = line.IndexOf(". ", StringComparison.Ordinal);

            return end < 0 ? line : line[..(end + 1)];
        }

        private static string ToText(RuleCatalogEntry entry)
        {
            var text = new StringBuilder();

            text.Append($"{entry.Name} ({entry.Kind}, scope {entry.Scope})\n\n");
            text.Append(PlainDescription(entry.Description)).Append("\n\n");

            if (entry.Properties.Count == 0) {
                text.Append("No property.\n");
            }
            else {
                text.Append("Properties:\n");

                foreach (var property in entry.Properties) {
                    text.Append($"  {property.Name} ({PlainType(property.Type)}");

                    if (!string.IsNullOrEmpty(property.DefaultValue) && property.DefaultValue != "*null*") {
                        text.Append($", default {property.DefaultValue}");
                    }

                    text.Append($"): {PlainDescription(property.Description)}\n");
                }
            }

            foreach (var example in entry.Examples) {
                text.Append($"\nExample: {PlainDescription(example.Description)}\n\n");

                foreach (var line in example.Yaml.Split('\n').Select(l => l.TrimEnd('\r'))
                                            .Where(l => l.Length > 0)) {
                    text.Append("  ").Append(line).Append('\n');
                }
            }

            return text.ToString();
        }

        private static async Task<string> ReadRuleContent(string fileOrDash, IConsole console)
        {
            if (fileOrDash == "-") {
                return console is OutputConsole outputConsole
                    ? outputConsole.StandardInputContent ?? string.Empty
                    : await Console.In.ReadToEndAsync();
            }

            if (!File.Exists(fileOrDash)) {
                throw new FileNotFoundException($"File not found : {fileOrDash}");
            }

            return await File.ReadAllTextAsync(fileOrDash);
        }

        private static Command BuildValidateCommand()
        {
            var command = new Command("validate",
                "Check a rule file without starting a proxy. Exits with 1 when the file cannot be used");

            var fileArgument = new Argument<string>("rule-file", "The rule file to check, - for stdin");
            var jsonOption = CreateJsonOption();

            command.AddArgument(fileArgument);
            command.AddOption(jsonOption);
            TlsClientDatabaseFile.AddOptions(command);

            command.SetHandler(async context => {
                // A filter on the name of a TLS client is checked against the clients start would know
                var tlsClientDatabase = TlsClientDatabaseFile.FromOptions(context);

                if (tlsClientDatabase == null) {
                    return;
                }

                var console = context.Console;
                var json = context.ParseResult.GetValueForOption(jsonOption);
                var content = await ReadRuleContent(context.ParseResult.GetValueForArgument(fileArgument), console);

                var messages = new List<ValidationMessage>();
                var ruleCount = 0;

                var ruleSet = new RuleConfigParser().TryGetRuleSetFromYaml(content, out var errors);

                messages.AddRange((errors ?? new List<RuleConfigReaderError>())
                    .Select(e => new ValidationMessage("error", e.Message)));

                if (ruleSet != null) {
                    var rules = ruleSet.Rules.SelectMany(r => r.GetAllRules()).ToList();
                    var setting = FluxzySetting.CreateDefault();

                    ruleCount = rules.Count;
                    setting.AddAlterationRules(rules);
                    setting.SetTlsClientDatabase(tlsClientDatabase);

                    messages.AddRange(AggregateFluxzySettingAnalyzer.Instance.Validate(setting)
                        .Where(r => r.Level != ValidationRuleLevel.Information)
                        .Select(r => new ValidationMessage(
                            r.Level == ValidationRuleLevel.Warning ? "warning" : "error", r.Message)));
                }

                var valid = messages.All(m => m.Level != "error");

                if (json) {
                    console.Out.Write(JsonSerializer.Serialize(new {
                        Valid = valid,
                        RuleCount = ruleCount,
                        Messages = messages
                    }, DissectJsonOptions.Indented) + "\n");
                }
                else {
                    foreach (var message in messages) {
                        console.Out.Write($"{message.Level}: {message.Message}\n");
                    }

                    console.Out.Write(valid ? $"Valid, {ruleCount} rule(s)\n" : "Invalid\n");
                }

                if (!valid) {
                    context.ExitCode = 1;
                }
            });

            return command;
        }

        private static Command BuildSchemaCommand()
        {
            var command = new Command("schema",
                "Print a JSON schema of the rule file, with every filter and action. " +
                "YAML editors use it for completion and checks");

            command.SetHandler(console => {
                console.Out.Write(RuleSchemaBuilder.Build(RuleCatalog.GetEntries())
                                                   .ToJsonString(new JsonSerializerOptions { WriteIndented = true })
                                  + "\n");
            }, new ConsoleBinder());

            return command;
        }

        private static Command BuildTestCommand()
        {
            var command = new Command("test",
                "Tell which exchanges of a capture the filter of each rule matches, without applying anything. " +
                "A filter that depends on the live connection matches nothing. A filter on the TLS fingerprint " +
                "of the client needs a capture that holds the JA4 of its clients");

            var fileArgument = new Argument<string>("rule-file", "The rule file, - for stdin");

            var captureArgument = new Argument<string>(
                "input-file-or-directory",
                "The capture: a fluxzy archive, a HAR or SAZ file, or a dump directory");

            var jsonOption = CreateJsonOption();

            command.AddArgument(fileArgument);
            command.AddArgument(captureArgument);
            command.AddOption(jsonOption);
            TlsClientDatabaseFile.AddOptions(command);

            command.SetHandler(async context => {
                var tlsClientDatabase = TlsClientDatabaseFile.FromOptions(context);

                if (tlsClientDatabase == null) {
                    return;
                }

                var setting = FluxzySetting.CreateDefault().SetTlsClientDatabase(tlsClientDatabase);
                var console = context.Console;
                var json = context.ParseResult.GetValueForOption(jsonOption);
                var content = await ReadRuleContent(context.ParseResult.GetValueForArgument(fileArgument), console);

                // An invalid file is reported the way start does
                var rules = RuleFileWatcher.Parse(content);
                var importedArchives = new List<ImportedArchive>();

                try {
                    using var reader = ImportedArchive.OpenReader(
                        context.ParseResult.GetValueForArgument(captureArgument), importedArchives);

                    var exchanges = reader.ReadAllExchanges().OrderBy(e => e.Id).ToList();
                    var hasJa4 = exchanges.Any(e => e.ClientJa4 != null);
                    var hasH2Fingerprint = exchanges.Any(e => e.ClientH2Fingerprint != null);

                    var results = rules
                                  .Select((rule, index) => Evaluate(
                                      index, rule, exchanges, reader, setting, hasJa4, hasH2Fingerprint))
                                  .ToList();

                    if (json) {
                        console.Out.Write(JsonSerializer.Serialize(new {
                            ExchangeCount = exchanges.Count,
                            Rules = results
                        }, DissectJsonOptions.Indented) + "\n");

                        return;
                    }

                    foreach (var result in results) {
                        console.Out.Write($"rule {result.Index}: {result.Filter} -> {result.Action}\n");

                        console.Out.Write(result.Error != null
                            ? $"  not evaluated: {result.Error}\n"
                            : $"  {result.MatchCount} of {exchanges.Count} exchange(s)" +
                              (result.MatchCount == 0 ? "\n" : $": {string.Join(",", result.ExchangeIds)}\n"));

                        if (result.Note != null) {
                            console.Out.Write($"  note: {result.Note}\n");
                        }
                    }
                }
                finally {
                    foreach (var importedArchive in importedArchives) {
                        importedArchive.Dispose();
                    }
                }
            });

            return command;
        }

        /// <summary>
        /// True when the filter, or a filter it combines, reads the TLS fingerprint of the client
        /// </summary>
        private static bool ReadsClientFingerprint(Filter filter)
        {
            return filter is IClientHelloConsumer
                   || (filter is FilterCollection collection && collection.Children.Any(ReadsClientFingerprint));
        }

        /// <summary>
        /// True when the filter, or a filter it combines, reads the HTTP/2 fingerprint of the client
        /// </summary>
        private static bool ReadsClientH2Fingerprint(Filter filter)
        {
            return filter is IClientH2FingerprintConsumer
                   || (filter is FilterCollection collection && collection.Children.Any(ReadsClientH2Fingerprint));
        }

        private static string? GetFingerprintNote(
            Filter filter, int exchangeCount, bool captureHasJa4, bool captureHasH2Fingerprint)
        {
            if (exchangeCount == 0)
                return null;

            if (!captureHasJa4 && ReadsClientFingerprint(filter)) {
                return "this filter reads the TLS fingerprint of the client, and no exchange of this capture " +
                       "holds a JA4. Capture with --collect-fingerprint, or with a rule that reads the " +
                       "fingerprint, to have it";
            }

            if (!captureHasH2Fingerprint && ReadsClientH2Fingerprint(filter)) {
                return "this filter reads the HTTP/2 fingerprint of the client, and no exchange of this capture " +
                       "holds one. Capture with a rule that reads the fingerprint, or with --collect-fingerprint " +
                       "and --serve-h2, to have it";
            }

            return null;
        }

        private static RuleTestResult Evaluate(
            int index, Rule rule, List<ExchangeInfo> exchanges, IArchiveReader reader, FluxzySetting setting,
            bool captureHasJa4, bool captureHasH2Fingerprint)
        {
            var ids = new List<int>();
            string? error = null;

            try {
                rule.Filter.Init(new StartupContext(setting, new VariableContext(), null!));
            }
            catch (Exception) {
                // A filter that needs nothing at startup does not care
            }

            foreach (var exchange in exchanges) {
                try {
                    var authority = new Authority(exchange.KnownAuthority, exchange.KnownPort, exchange.Secure);

                    if (rule.Filter.Apply(null, authority, exchange,
                            new ExchangeInfoFilteringContext(reader, exchange.Id))) {
                        ids.Add(exchange.Id);
                    }
                }
                catch (NullReferenceException) {
                    // The filter reads the live connection, which a capture does not hold
                    error = "this filter needs a live exchange and cannot be evaluated on a capture";
                    ids.Clear();

                    break;
                }
            }

            return new RuleTestResult {
                Index = index,
                Name = rule.Name,
                Filter = rule.Filter.FriendlyName,
                Action = rule.Action.FriendlyName,
                MatchCount = ids.Count,
                ExchangeIds = ids,
                Error = error,
                Note = GetFingerprintNote(rule.Filter, exchanges.Count, captureHasJa4, captureHasH2Fingerprint)
            };
        }

        private record ValidationMessage(string Level, string Message);

        private class RuleTestResult
        {
            public int Index { get; init; }

            public string? Name { get; init; }

            public string Filter { get; init; } = string.Empty;

            public string Action { get; init; } = string.Empty;

            public int MatchCount { get; init; }

            public List<int> ExchangeIds { get; init; } = new();

            public string? Error { get; init; }

            public string? Note { get; init; }
        }
    }
}
