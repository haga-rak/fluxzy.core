// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.CommandLine;
using System.CommandLine.Builder;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.CommandLine.IO;
using System.CommandLine.Parsing;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Cli.Commands;
using Fluxzy.Core;

namespace Fluxzy.Cli
{
    public static class FluxzyStartup
    {
#if !NET11_0_OR_GREATER
        private static int _decodersRegistered;
#endif

        public static async Task<int> Run(string[] args, OutputConsole? outputConsole, CancellationToken token,
            EnvironmentProvider? environmentProvider = null)
        {
#if !NET11_0_OR_GREATER
            if (Interlocked.Exchange(ref _decodersRegistered, 1) == 0)
                ContentDecoderRegistry.Register(new ZstandardContentDecoder());
#endif

            var currentEnvironmentProvider = environmentProvider ?? new SystemEnvironmentProvider();

            if (currentEnvironmentProvider.GetEnvironmentVariable("FLUXZY_STDOUT_ARGS") == "1") {

                if (outputConsole == null)
                {
                    Console.WriteLine(string.Join(" ", args));
                }
                else
                {
                    outputConsole.WriteLine(string.Join(" ", args));
                }
            }

            var rootCommand =
                new RootCommand(
                    "CLI tool for recording, analyzing and altering HTTP/1.1, H2, WebSocket traffic over plain or secure channels. Visit https://fluxzy.io for more info.");

            var instanceIdentifier = Guid.NewGuid().ToString();

            var startCommandBuilder = new StartCommandBuilder(instanceIdentifier, currentEnvironmentProvider, null);
            var certificateCommandBuilder = new CertificateCommandBuilder();
            var packCommandBuilder = new PackCommandBuilder();
            var dissectCommandBuilder = new DissectCommandBuilder();
            var shellCommandBuilder = new ShellCommandBuilder();

            rootCommand.Add(startCommandBuilder.Build(token));
            rootCommand.Add(new RunCommandBuilder(startCommandBuilder).Build(token));
            rootCommand.Add(new StopCommandBuilder().Build(token));
            rootCommand.Add(certificateCommandBuilder.Build(currentEnvironmentProvider));
            rootCommand.Add(packCommandBuilder.Build());
            rootCommand.Add(dissectCommandBuilder.Build());
            rootCommand.Add(new Fluxzy.Cli.Commands.Diffs.DiffCommandBuilder().Build());
            rootCommand.Add(new Fluxzy.Cli.Commands.Replays.ReplayCommandBuilder().Build(token));
            rootCommand.Add(new Fluxzy.Cli.Commands.Rules.RuleCommandBuilder().Build());
            rootCommand.Add(new Fluxzy.Cli.Commands.TlsClients.TlsClientCommandBuilder().Build(token));
            rootCommand.Add(shellCommandBuilder.Build(currentEnvironmentProvider));
            rootCommand.Add(new Fluxzy.Cli.Commands.Updates.UpdateCommandBuilder()
                .Build(currentEnvironmentProvider, token));

            var final = new CommandLineBuilder(rootCommand)
                        .UseVersionOption("-v", "--version")
                        .UseHelp()
                        .UseEnvironmentVariableDirective()
                        .UseParseDirective()
                        .UseTypoCorrections()
                        .AddMiddleware(async (context, next) => {
                            if (context.ParseResult.Errors.Count > 0) {
                                ErrorReporter.ReportUsage(context);
                                context.ExitCode = 1;

                                if (context.ParseResult.Tokens.Count == 0) {
                                    // Called alone, fluxzy still shows what it can do
                                    context.HelpBuilder.Write(new HelpContext(context.HelpBuilder,
                                        context.ParseResult.CommandResult.Command,
                                        context.Console.Out.CreateTextWriter(), context.ParseResult));
                                }

                                return;
                            }

                            await next(context);
                        }, MiddlewareOrder.ErrorReporting)
                        .CancelOnProcessTermination()
                        .UseExceptionHandler((e, context) => {
                            ErrorReporter.ReportFailure(context, e);
                            context.ExitCode = 1;
                        }, 1)
                        .Build();

            try {
                var exitCode = outputConsole == null
                    ? await final.InvokeAsync(args)
                    : await final.InvokeAsync(args, outputConsole);

                return exitCode;
            }
            catch (Exception ex) {
                Console.WriteLine(ex.Message);

                return 1;
            }
        }
    }
}
