// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.IO;
using System.Linq;
using System.Text.Json;
using Fluxzy.Cli.Commands.Dissects.Json;

namespace Fluxzy.Cli.Commands
{
    /// <summary>
    /// Writes the errors of a command on stderr: as text, or as a JSON object when the
    /// command was asked for JSON output, so that a caller parses one format only.
    /// </summary>
    internal static class ErrorReporter
    {
        public const string UsageKind = "usage";

        public const string FailureKind = "failure";

        private static readonly HashSet<string> JsonOptions = new(StringComparer.Ordinal) {
            "--json", "-j", "--ndjson"
        };

        /// <summary>
        /// The arguments could not be understood. The message is followed by where to find
        /// the usage, instead of the whole help text.
        /// </summary>
        public static void ReportUsage(InvocationContext context)
        {
            var message = string.Join("\n", context.ParseResult.Errors.Select(e => e.Message).Distinct());
            var helpCommand = $"{GetCommandPath(context.ParseResult.CommandResult.Command)} --help";

            if (IsJsonRequested(context)) {
                WriteJson(context, UsageKind, message, helpCommand);

                return;
            }

            WriteText(context, message);
            context.Console.Error.WriteLine($"Run `{helpCommand}` for usage.");
        }

        public static void ReportFailure(InvocationContext context, Exception exception)
        {
            if (IsJsonRequested(context)) {
                WriteJson(context, FailureKind, exception.Message, null);

                return;
            }

            WriteText(context, exception.Message);
        }

        private static bool IsJsonRequested(InvocationContext context)
        {
            return context.ParseResult.Tokens.Any(t => JsonOptions.Contains(t.Value));
        }

        private static void WriteJson(InvocationContext context, string kind, string message, string? help)
        {
            context.Console.Error.WriteLine(JsonSerializer.Serialize(new {
                Error = new {
                    Kind = kind,
                    Message = message,
                    Help = help
                }
            }, DissectJsonOptions.Compact));
        }

        private static void WriteText(InvocationContext context, string message)
        {
            Console.ForegroundColor = ConsoleColor.Red;

            try {
                context.Console.Error.WriteLine(message);
            }
            finally {
                Console.ResetColor();
            }
        }

        private static string GetCommandPath(Command command)
        {
            var names = new List<string>();

            for (Symbol? current = command; current is Command currentCommand;
                 current = currentCommand.Parents.OfType<Command>().FirstOrDefault()) {
                names.Add(currentCommand is RootCommand ? "fluxzy" : currentCommand.Name);
            }

            names.Reverse();

            return string.Join(" ", names);
        }
    }
}
