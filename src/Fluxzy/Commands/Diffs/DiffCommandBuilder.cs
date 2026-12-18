// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Fluxzy.Cli.Commands.Dissects.Json;
using Fluxzy.Readers;

namespace Fluxzy.Cli.Commands.Diffs
{
    /// <summary>
    /// fluxzy diff a b: what differs between two captures, or between two exchanges with --id
    /// </summary>
    public class DiffCommandBuilder
    {
        public Command Build()
        {
            var command = new Command("diff",
                "Compare two captures, or two exchanges with --id. Exchanges are paired on method and url");

            var firstArgument = new Argument<string>(
                "a", "The reference capture: a fluxzy archive, a HAR or SAZ file, or a dump directory");

            var secondArgument = new Argument<string?>(
                "b",
                "The capture to compare to the reference. Can be left out with --id, to compare two " +
                "exchanges of the same capture") {
                Arity = ArgumentArity.ZeroOrOne
            };

            var idOption = new Option<string?>(
                "--id",
                "Compare two exchanges whatever their url, as <id in a>,<id in b>. Example: --id 12,34");

            var jsonOption = new Option<bool>(
                new[] { "--json", "-j" }, () => false, "Output the differences as JSON");

            var ignoreHeaderOption = new Option<List<string>>(
                "--ignore-header",
                "Header to leave out of the comparison, added to the default list " +
                $"({string.Join(", ", ArchiveDiffOptions.DefaultIgnoredHeaders)}). Can be repeated") {
                Arity = ArgumentArity.OneOrMore
            };

            var ignoreQueryOption = new Option<bool>(
                "--ignore-query", () => false, "Pair the exchanges on the url without its query");

            var ignoreBodyOption = new Option<bool>(
                "--ignore-body", () => false, "Leave the bodies out of the comparison");

            var exitCodeOption = new Option<bool>(
                "--exit-code", () => false, "Exit with 1 when there are differences, 0 otherwise");

            command.AddArgument(firstArgument);
            command.AddArgument(secondArgument);
            command.AddOption(idOption);
            command.AddOption(jsonOption);
            command.AddOption(ignoreHeaderOption);
            command.AddOption(ignoreQueryOption);
            command.AddOption(ignoreBodyOption);
            command.AddOption(exitCodeOption);

            command.SetHandler(context => {
                var parseResult = context.ParseResult;
                var first = parseResult.GetValueForArgument(firstArgument);
                var second = parseResult.GetValueForArgument(secondArgument);
                var ids = parseResult.GetValueForOption(idOption);
                var json = parseResult.GetValueForOption(jsonOption);

                var options = new ArchiveDiffOptions {
                    IgnoreQuery = parseResult.GetValueForOption(ignoreQueryOption),
                    IgnoreBody = parseResult.GetValueForOption(ignoreBodyOption)
                };

                foreach (var header in parseResult.GetValueForOption(ignoreHeaderOption) ?? new List<string>()) {
                    options.IgnoredHeaders.Add(header.Trim());
                }

                if (second == null && ids == null) {
                    throw new ArgumentException("A second capture is expected, or --id to compare two exchanges");
                }

                var importedArchives = new List<ImportedArchive>();

                try {
                    using var readerA = ImportedArchive.OpenReader(first, importedArchives);
                    using var readerB = ImportedArchive.OpenReader(second ?? first, importedArchives);

                    var result = ids == null
                        ? ArchiveDiff.Compare(readerA, readerB, options)
                        : CompareTwoExchanges(readerA, readerB, ids, options);

                    context.Console.Out.Write(json
                        ? JsonSerializer.Serialize(result, DissectJsonOptions.Indented) + "\n"
                        : ToText(result));

                    if (parseResult.GetValueForOption(exitCodeOption) && !result.Summary.Identical) {
                        context.ExitCode = 1;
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

        private static ArchiveDiffResult CompareTwoExchanges(
            IArchiveReader readerA, IArchiveReader readerB, string ids, ArchiveDiffOptions options)
        {
            var parts = ids.Split(',', StringSplitOptions.TrimEntries);

            if (parts.Length != 2 || !int.TryParse(parts[0], out var idA) || !int.TryParse(parts[1], out var idB)) {
                throw new ArgumentException($"Invalid --id value \"{ids}\". Two exchange ids are expected: 12,34");
            }

            var a = readerA.ReadExchange(idA) ?? throw new ArgumentException($"No exchange {idA} in a");
            var b = readerB.ReadExchange(idB) ?? throw new ArgumentException($"No exchange {idB} in b");

            var change = ArchiveDiff.CompareExchanges(readerA, a, readerB, b, options);
            var result = new ArchiveDiffResult();

            if (change.Differences.Count == 0) {
                result.Summary.Same = 1;
            }
            else {
                result.Changed.Add(change);
                result.Summary.Changed = 1;
            }

            return result;
        }

        internal static string ToText(ArchiveDiffResult result)
        {
            var text = new StringBuilder();

            foreach (var exchange in result.Removed) {
                text.Append($"removed  {exchange.Method} {exchange.Url} (a: {exchange.Id}, status {exchange.Status})\n");
            }

            foreach (var exchange in result.Added) {
                text.Append($"added    {exchange.Method} {exchange.Url} (b: {exchange.Id}, status {exchange.Status})\n");
            }

            foreach (var change in result.Changed) {
                var url = change.A.Url == change.B.Url ? change.A.Url : $"{change.A.Url} -> {change.B.Url}";
                var method = change.A.Method == change.B.Method
                    ? change.A.Method
                    : $"{change.A.Method} -> {change.B.Method}";

                text.Append($"changed  {method} {url} (a: {change.A.Id}, b: {change.B.Id})\n");

                foreach (var difference in change.Differences) {
                    text.Append($"  {difference.Field}: {difference.A ?? "(none)"} -> {difference.B ?? "(none)"}\n");
                }

                if (change.DurationDeltaMs != null) {
                    text.Append($"  duration: {change.DurationDeltaMs:+0.##;-0.##;0} ms\n");
                }
            }

            var summary = result.Summary;

            text.Append($"{summary.Same} same, {summary.Changed} changed, {summary.Added} added, " +
                        $"{summary.Removed} removed\n");

            return text.ToString();
        }
    }
}
