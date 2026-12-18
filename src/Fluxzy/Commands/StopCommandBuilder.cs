// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.IO;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Fluxzy.Cli.Commands
{
    /// <summary>
    /// fluxzy stop ready-file: ends a session started with --ready-file and waits until its
    /// output is complete.
    /// </summary>
    public class StopCommandBuilder
    {
        private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(50);

        public Command Build(CancellationToken cancellationToken)
        {
            var command = new Command("stop",
                "End a capturing session started with --ready-file and wait until it is over, " +
                "archive packed included");

            var readyFileArgument = new Argument<FileInfo>(
                "ready-file",
                description: "The ready file of the session to end",
                parse: a => new FileInfo(a.Tokens.First().Value)) {
                Arity = ArgumentArity.ExactlyOne
            };

            var waitOption = new Option<int>(
                "--wait",
                description: "Seconds to wait for the session to end before giving up",
                getDefaultValue: () => 30);

            command.AddArgument(readyFileArgument);
            command.AddOption(waitOption);

            command.SetHandler(context => Run(context,
                context.ParseResult.GetValueForArgument(readyFileArgument),
                context.ParseResult.GetValueForOption(waitOption), cancellationToken));

            return command;
        }

        private static async Task Run(
            InvocationContext context, FileInfo readyFile, int waitSeconds, CancellationToken processToken)
        {
            var error = context.Console.Error;

            if (!readyFile.Exists) {
                error.WriteLine($"No running session, the ready file `{readyFile.FullName}` does not exist");
                context.ExitCode = 1;

                return;
            }

            var content = ReadyFileContent.TryRead(readyFile.FullName);

            if (content == null) {
                error.WriteLine($"`{readyFile.FullName}` is not a ready file");
                context.ExitCode = 1;

                return;
            }

            if (!IsRunning(content.Pid)) {
                error.WriteLine($"The session of `{readyFile.FullName}` is not running anymore " +
                                $"(process {content.Pid})");
                context.ExitCode = 1;

                return;
            }

            var stopFilePath = SessionStopConditions.GetStopFilePath(readyFile.FullName);

            await File.WriteAllTextAsync(stopFilePath, string.Empty);

            using var linkedSource = CancellationTokenSource.CreateLinkedTokenSource(
                processToken, context.GetCancellationToken());

            var start = Stopwatch.GetTimestamp();

            // The session removes its ready file last, once the archive is packed
            while (File.Exists(readyFile.FullName) && IsRunning(content.Pid)) {
                if (Stopwatch.GetElapsedTime(start) >= TimeSpan.FromSeconds(waitSeconds)
                    || linkedSource.IsCancellationRequested) {
                    ExportedCertificateAuthority.TryDelete(stopFilePath);

                    error.WriteLine($"The session did not end within {waitSeconds} s");
                    context.ExitCode = 1;

                    return;
                }

                await Task.Delay(PollInterval);
            }

            ExportedCertificateAuthority.TryDelete(stopFilePath);

            context.Console.Out.WriteLine("Session ended");
        }

        private static bool IsRunning(int processId)
        {
            try {
                using var process = Process.GetProcessById(processId);

                return !process.HasExited;
            }
            catch (ArgumentException) {
                return false;
            }
            catch (InvalidOperationException) {
                return false;
            }
        }
    }
}
