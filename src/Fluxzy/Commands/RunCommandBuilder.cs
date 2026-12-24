// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.IO;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Rules;

namespace Fluxzy.Cli.Commands
{
    /// <summary>
    /// fluxzy run -- command: a capture session that lasts as long as a child process,
    /// which is configured to go through the proxy.
    /// </summary>
    public class RunCommandBuilder
    {
        /// <summary>
        /// Exit code when --timeout or --idle-timeout ended the session before the command
        /// </summary>
        public const int ExitCodeTimeout = 124;

        /// <summary>
        /// Exit code when fluxzy itself fails. The values follow what env, timeout and docker run use.
        /// </summary>
        public const int ExitCodeFluxzyFailure = 125;

        /// <summary>
        /// Exit code when the command exists but cannot be started
        /// </summary>
        public const int ExitCodeCommandNotExecutable = 126;

        /// <summary>
        /// Exit code when the command is not found
        /// </summary>
        public const int ExitCodeCommandNotFound = 127;

        /// <summary>
        /// Environment variables that point to a file replacing the trust store of the client
        /// </summary>
        internal static readonly string[] TrustStoreVariables = {
            "SSL_CERT_FILE", "CURL_CA_BUNDLE", "REQUESTS_CA_BUNDLE", "GIT_SSL_CAINFO", "AWS_CA_BUNDLE"
        };

        /// <summary>
        /// Environment variables that point to certificates added to the trust store of the client
        /// </summary>
        internal static readonly string[] ExtraCertificateVariables = {
            "NODE_EXTRA_CA_CERTS"
        };

        internal static readonly string[] ProxyVariables = {
            "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY"
        };

        private static readonly TimeSpan ChildExitGracePeriod = TimeSpan.FromSeconds(5);

        private readonly StartCommandBuilder _startCommandBuilder;

        public RunCommandBuilder(StartCommandBuilder startCommandBuilder)
        {
            _startCommandBuilder = startCommandBuilder;
        }

        public Command Build(CancellationToken cancellationToken)
        {
            var command = new Command("run",
                "Run a command through a capturing session that ends when the command exits. " +
                "Example: fluxzy run -o capture.fxzy -- curl https://www.example.com");

            var commandArgument = new Argument<string[]>(
                "command",
                "The command to run followed by its arguments, after -- to keep its options apart from the " +
                "ones of fluxzy. The proxy listens on a free local port and the command gets the proxy and CA " +
                "environment variables (HTTP_PROXY, HTTPS_PROXY, SSL_CERT_FILE, NODE_EXTRA_CA_CERTS, ...). " +
                "The exit code is the one of the command, or 124 when a timeout ends it, 125 when fluxzy " +
                "fails, 126 when the command cannot be started and 127 when it is not found") {
                Arity = ArgumentArity.OneOrMore
            };

            command.AddArgument(commandArgument);

            command.AddOption(StartCommandOptions.CreateListenInterfaceOption(0));
            command.AddOption(StartCommandOptions.CreateOutputFileOption());
            command.AddOption(StartCommandOptions.CreateDumpToFolderOption());
            command.AddOption(StartCommandOptions.CreateRuleFileOption());
            command.AddOption(StartCommandOptions.CreateRuleStdinOption());
            command.AddOption(StartCommandOptions.CreateSkipRemoteCertificateValidation());
            command.AddOption(StartCommandOptions.CreateSkipSslOption());
            command.AddOption(StartCommandOptions.CreateBouncyCastleOption());
            command.AddOption(StartCommandOptions.CreatePlatformAeadOption());
            command.AddOption(StartCommandOptions.CreateMirrorFingerprintOption());
            command.AddOption(StartCommandOptions.CreateMirrorPolicyOption());
            command.AddOption(StartCommandOptions.CreateCollectFingerprintOption());
            command.AddOption(StartCommandOptions.CreateTlsClientDatabaseOption());
            command.AddOption(StartCommandOptions.CreateNoBuiltInTlsClientsOption());
            command.AddOption(StartCommandOptions.CreateTcpDumpOption());
            command.AddOption(StartCommandOptions.CreateOutOfProcCaptureOption());
            command.AddOption(StartCommandOptions.CreateCaptureLoopbackOption());
            command.AddOption(StartCommandOptions.CreateSkipCertInstallOption());
            command.AddOption(StartCommandOptions.CreateNoCertCacheOption());
            command.AddOption(StartCommandOptions.CreateCertificateFileOption());
            command.AddOption(StartCommandOptions.CreateCertificatePasswordOption());
            command.AddOption(StartCommandOptions.CreateUaParsingOption());
            command.AddOption(StartCommandOptions.CreateUser502Option());
            command.AddOption(StartCommandOptions.CreateProxyAuthenticationOption());
            command.AddOption(StartCommandOptions.CreateProxyBuffer());
            command.AddOption(StartCommandOptions.CreateMaxConnectionPerHost());
            command.AddOption(StartCommandOptions.CreateEnableProcessTrackingOption());
            command.AddOption(StartCommandOptions.CreateNoAndroidEmulatorOption());
            command.AddOption(StartCommandOptions.CreateServeH2Option());
            command.AddOption(StartCommandOptions.CreateRecoverHostNameFromSniOption());
            command.AddOption(StartCommandOptions.CreateProtoDirectoryOption());
            command.AddOption(StartCommandOptions.CreateTraceOption());
            command.AddOption(StartCommandOptions.CreateSkipInternalRulesOption());
            command.AddOption(StartCommandOptions.CreateTimeoutOption());
            command.AddOption(StartCommandOptions.CreateIdleTimeoutOption());

            var hideRuleEnvironmentOption = new Option<bool>(
                "--hide-rule-env",
                "Remove from the environment of the command the variables that the rules read with " +
                "`${env.NAME}`. fluxzy still reads them: a secret that a rule adds to the requests is not " +
                "handed to the command as well");

            command.AddOption(hideRuleEnvironmentOption);

            command.SetHandler(context => Run(context, commandArgument, hideRuleEnvironmentOption,
                cancellationToken));

            return command;
        }

        private async Task Run(
            InvocationContext context, Argument<string[]> commandArgument, Option<bool> hideRuleEnvironmentOption,
            CancellationToken processToken)
        {
            var commandLine = context.ParseResult.GetValueForArgument(commandArgument);
            var hideRuleEnvironment = context.ParseResult.GetValueForOption(hideRuleEnvironmentOption);
            var credential = context.Value<NetworkCredential?>("proxy-auth-basic");

            int? commandExitCode = null;

            var sessionOptions = new CaptureSessionOptions {
                // Like env or time, fluxzy stays silent unless something fails: both outputs
                // belong to the command
                StatusOutput = StatusOutput.None,
                Body = async (session, token) => {
                    commandExitCode = await RunCommand(commandLine, session, credential, hideRuleEnvironment,
                        token);
                }
            };

            try {
                await _startCommandBuilder.RunSession(context, processToken, sessionOptions);
            }
            catch (Exception ex) {
                context.Console.Error.WriteLine(ex.Message);
                context.ExitCode = ExitCodeFluxzyFailure;

                return;
            }

            // Without an exit code the command never ran: the session failed before reaching it
            context.ExitCode = commandExitCode ?? ExitCodeFluxzyFailure;
        }

        private static async Task<int> RunCommand(
            string[] commandLine, CaptureSession session, NetworkCredential? credential, bool hideRuleEnvironment,
            CancellationToken token)
        {
            using var certificateAuthority =
                ExportedCertificateAuthority.Create(session.Setting, session.InstanceIdentifier);

            var startInfo = new ProcessStartInfo(commandLine[0]) {
                UseShellExecute = false
            };

            foreach (var argument in commandLine.Skip(1)) {
                startInfo.ArgumentList.Add(argument);
            }

            var variables = CreateEnvironmentVariables(session.EndPoints, credential, certificateAuthority);

            foreach (var (name, value) in variables) {
                if (value == null) {
                    startInfo.Environment.Remove(name);
                }
                else {
                    startInfo.Environment[name] = value;
                }
            }

            if (hideRuleEnvironment) {
                foreach (var name in GetRuleEnvironmentVariables(session.Setting, startInfo.Environment.Keys)) {
                    startInfo.Environment.Remove(name);
                }
            }

            using var process = new Process { StartInfo = startInfo };

            try {
                process.Start();
            }
            catch (Win32Exception ex) {
                session.Error.WriteLine($"Cannot run `{commandLine[0]}`: {ex.Message}");

                // ERROR_FILE_NOT_FOUND / ENOENT
                return ex.NativeErrorCode == 2 ? ExitCodeCommandNotFound : ExitCodeCommandNotExecutable;
            }

            try {
                await process.WaitForExitAsync(token);
            }
            catch (OperationCanceledException) {
                if (session.StopReason != null) {
                    session.Error.WriteLine($"Ending `{commandLine[0]}`, {session.StopReason}");

                    process.Kill(true);
                    await process.WaitForExitAsync(CancellationToken.None);

                    return ExitCodeTimeout;
                }

                // An interrupt from the terminal reaches the command too. Leave it the time to
                // exit on its own before ending it.
                using var graceSource = new CancellationTokenSource(ChildExitGracePeriod);

                try {
                    await process.WaitForExitAsync(graceSource.Token);
                }
                catch (OperationCanceledException) {
                    process.Kill(true);
                    await process.WaitForExitAsync(CancellationToken.None);
                }
            }

            return process.ExitCode;
        }

        /// <summary>
        /// The variables of an environment that the rules of a setting read with ${env.NAME}. The name of
        /// a variable has to match with its case, as it does when a rule runs.
        /// </summary>
        internal static IReadOnlyList<string> GetRuleEnvironmentVariables(
            FluxzySetting setting, IEnumerable<string> environmentNames)
        {
            var readByRules = RuleEnvironmentVariables.ReadBy(setting.AlterationRules);

            return environmentNames.Where(name => readByRules.ContainsKey(name)).ToList();
        }

        /// <summary>
        /// The environment variables to apply to the command. A null value removes the variable.
        /// </summary>
        internal static IReadOnlyList<KeyValuePair<string, string?>> CreateEnvironmentVariables(
            IReadOnlyCollection<IPEndPoint> endPoints, NetworkCredential? credential,
            ExportedCertificateAuthority certificateAuthority)
        {
            return CreateEnvironmentVariables(CreateProxyUrl(endPoints.First(), credential), certificateAuthority);
        }

        internal static IReadOnlyList<KeyValuePair<string, string?>> CreateEnvironmentVariables(
            string proxyUrl, ExportedCertificateAuthority certificateAuthority)
        {
            var result = new List<KeyValuePair<string, string?>>();

            foreach (var name in ProxyVariables) {
                // curl reads http_proxy in lower case only, others read the upper case form
                result.Add(new(name, proxyUrl));
                result.Add(new(name.ToLowerInvariant(), proxyUrl));
            }

            result.Add(new("NO_PROXY", null));
            result.Add(new("no_proxy", null));

            foreach (var name in TrustStoreVariables) {
                result.Add(new(name, certificateAuthority.BundlePath));
            }

            foreach (var name in ExtraCertificateVariables) {
                result.Add(new(name, certificateAuthority.CertificatePath));
            }

            // Node.js reads the proxy variables only when asked to
            result.Add(new("NODE_USE_ENV_PROXY", "1"));

            return result;
        }

        internal static string CreateProxyUrl(IPEndPoint endPoint, NetworkCredential? credential)
        {
            var address = endPoint.Address;

            // A wildcard address is not connectable
            if (address.Equals(IPAddress.Any)) {
                address = IPAddress.Loopback;
            }
            else if (address.Equals(IPAddress.IPv6Any)) {
                address = IPAddress.IPv6Loopback;
            }

            var host = address.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{address}]" : address.ToString();

            var userInfo = credential == null
                ? string.Empty
                : $"{Uri.EscapeDataString(credential.UserName)}:{Uri.EscapeDataString(credential.Password)}@";

            return $"http://{userInfo}{host}:{endPoint.Port}";
        }
    }
}
