// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.IO;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Archiving.Har;
using Fluxzy.Archiving.Saz;
using Fluxzy.Certificates;
using Fluxzy.Core;
using Fluxzy.Core.Pcap;
using Fluxzy.Core.Pcap.Cli.Clients;
using Fluxzy.Extensions;
using Fluxzy.Rules;
using Fluxzy.Utils.NativeOps.SystemProxySetup;
using Fluxzy.Cli.Commands.PrettyOutput;
using Microsoft.Extensions.Logging;

namespace Fluxzy.Cli.Commands
{
    public class StartCommandBuilder
    {
        private readonly string _instanceIdentifier;

        public readonly List<DirectoryPackager> Packagers = new() {
            new FxzyDirectoryPackager(),
            new SazPackager(),
            new HttpArchivePackager()
        };

        private DirectoryInfo _tempDumpDirectory = null!;

        /// <summary>
        /// </summary>
        /// <param name="instanceIdentifier"></param>
        public StartCommandBuilder(string instanceIdentifier)
        {
            _instanceIdentifier = instanceIdentifier;
        }

        private DirectoryInfo TempDumpDirectory {
            get
            {
                if (_tempDumpDirectory != null!) {
                    return _tempDumpDirectory;
                }

                var path = Path.Combine(Environment.ExpandEnvironmentVariables("%TEMP%"),
                    "fluxzy.cli", _instanceIdentifier);

                return _tempDumpDirectory = new DirectoryInfo(path);
            }
        }

        public Command Build(CancellationToken cancellationToken)
        {
            var command = new Command("start", "Start a capturing session");

            command.AddOption(StartCommandOptions.CreateListenLocalhost());
            command.AddOption(StartCommandOptions.CreateListToAllInterfaces());
            command.AddOption(StartCommandOptions.CreateListenInterfaceOption());
            command.AddOption(StartCommandOptions.CreateOutputFileOption());
            command.AddOption(StartCommandOptions.CreateDumpToFolderOption());
            command.AddOption(StartCommandOptions.CreateRuleFileOption());
            command.AddOption(StartCommandOptions.CreateRuleStdinOption());
            command.AddOption(StartCommandOptions.CreateSystemProxyOption());
            command.AddOption(StartCommandOptions.CreateSkipRemoteCertificateValidation());
            command.AddOption(StartCommandOptions.CreateSkipSslOption());
            command.AddOption(StartCommandOptions.CreateBouncyCastleOption());
            command.AddOption(StartCommandOptions.CreateTcpDumpOption());
            command.AddOption(StartCommandOptions.CreateOutOfProcCaptureOption());
            command.AddOption(StartCommandOptions.CreateCaptureLoopbackOption());
            command.AddOption(StartCommandOptions.CreateSkipCertInstallOption());
            command.AddOption(StartCommandOptions.CreateNoCertCacheOption());
            command.AddOption(StartCommandOptions.CreateCertificateFileOption());
            command.AddOption(StartCommandOptions.CreateCertificatePasswordOption());
            command.AddOption(StartCommandOptions.CreateUaParsingOption());
            command.AddOption(StartCommandOptions.CreateUser502Option());
            command.AddOption(StartCommandOptions.CreateReverseProxyMode());
            command.AddOption(StartCommandOptions.CreateReverseProxyModePortOption());
            command.AddOption(StartCommandOptions.CreateProxyAuthenticationOption());
            command.AddOption(StartCommandOptions.CreateProxyBuffer());
            command.AddOption(StartCommandOptions.CreateMaxConnectionPerHost());
            command.AddOption(StartCommandOptions.CreateCounterOption());
            command.AddOption(StartCommandOptions.CreateEnableProcessTrackingOption());
            command.AddOption(StartCommandOptions.CreateNoAndroidEmulatorOption());
            command.AddOption(StartCommandOptions.CreatePrettyOutputOption());
            command.AddOption(StartCommandOptions.CreatePrettyMaxRowsOption());
            command.AddOption(StartCommandOptions.CreateServeH2Option());
            command.AddOption(StartCommandOptions.CreateRecoverHostNameFromSniOption());
            command.AddOption(StartCommandOptions.CreateEnableDiscoveryOption());
            command.AddOption(StartCommandOptions.CreateProtoDirectoryOption());
            command.AddOption(StartCommandOptions.CreateTraceOption());
            command.AddOption(StartCommandOptions.CreateSkipInternalRulesOption());
            command.AddOption(StartCommandOptions.CreateReadyFileOption());

            command.SetHandler(context => Run(context, cancellationToken));

            return command;
        }

        public async Task Run(InvocationContext invocationContext, CancellationToken processToken)
        {
            var proxyStartUpSetting = FluxzySetting.CreateDefault();

            var listenInterfaces = invocationContext.Value<List<IPEndPoint>>("listen-interface");
            var listenLocalHost = invocationContext.Value<bool>("llo");
            var listenAnyInterfaces = invocationContext.Value<bool>("lany");
            var outFileInfo = invocationContext.Value<FileInfo?>("output-file");
            var dumpDirectory = invocationContext.Value<DirectoryInfo?>("dump-folder");
            var registerAsSystemProxy = invocationContext.Value<bool>("system-proxy");
            var skipRemoteCertificateValidation = invocationContext.Value<bool>("insecure");
            var skipDecryption = invocationContext.Value<bool>("skip-ssl-decryption");
            var includeTcpDump = invocationContext.Value<bool>("include-dump");
            var installCert = invocationContext.Value<bool>("install-cert");
            var noCertCache = invocationContext.Value<bool>("no-cert-cache");
            var certFile = invocationContext.Value<FileInfo?>("cert-file");
            var certPassword = invocationContext.Value<string?>("cert-password");
            var ruleFile = invocationContext.Value<FileInfo?>("rule-file");
            var ruleStdin = invocationContext.Value<bool>("rule-stdin");
            var parseUserAgent = invocationContext.Value<bool>("parse-ua");
            var outOfProcCapture = invocationContext.Value<bool>("external-capture");
            var captureLoopback = invocationContext.Value<bool>("capture-loopback");
            var bouncyCastle = invocationContext.Value<bool>("bouncy-castle");
            var requestBuffer = invocationContext.Value<int?>("request-buffer");
            var maxConnectionPerHost = invocationContext.Value<int>("max-upstream-connection");
            var count = invocationContext.Value<int?>("max-capture-count");
            var use502 = invocationContext.Value<bool>("use-502");
            var proxyMode = invocationContext.Value<ProxyMode>("mode");
            var modeReversePort = invocationContext.Value<int?>("mode-reverse-port");
            var proxyBasicAuthCredential = invocationContext.Value<NetworkCredential?>("proxy-auth-basic");
            var enableProcessTracking = invocationContext.Value<bool>("enable-process-tracking");
            var noAndroidEmulator = invocationContext.Value<bool>("no-android-emulator");
            var prettyOutput = invocationContext.Value<bool>("pretty");
            var prettyMaxRows = invocationContext.Value<int>("pretty-max-rows");
            var serveH2 = invocationContext.Value<bool>("serve-h2");
            var recoverHostNameFromSni = invocationContext.Value<bool>("recover-host-from-sni");
            var enableDiscovery = invocationContext.Value<bool>("enable-discovery");
            var protoDirectories = invocationContext.Value<List<string>>("proto-dir");
            var traceMode = invocationContext.Value<TraceMode>("trace");
            var skipInternalRules = invocationContext.Value<bool>("skip-internal-rules");
            var readyFileInfo = invocationContext.Value<FileInfo?>("ready-file");

            FluxzySharedSetting.Use528 = !use502;

            if (captureLoopback)
                FluxzySharedSetting.CaptureLoopbackTraffic = true;

            var invokeCancellationToken = invocationContext.GetCancellationToken();

            using var linkedTokenSource =
                processToken == default
                    ? CancellationTokenSource.CreateLinkedTokenSource(
                        invokeCancellationToken)
                    : CancellationTokenSource.CreateLinkedTokenSource(
                        processToken, invokeCancellationToken);

            if (requestBuffer.HasValue && requestBuffer >= 16) {
                FluxzySharedSetting.RequestProcessingBuffer = requestBuffer.Value;
            }

            FluxzySharedSetting.MaxConnectionPerHost = maxConnectionPerHost;

            var cancellationToken = linkedTokenSource.Token;

            proxyStartUpSetting.MaxExchangeCount = count;
            proxyStartUpSetting.ClearBoundAddresses();

            if (proxyMode == ProxyMode.ReverseSecure) {
                if (registerAsSystemProxy) {
                    throw new ArgumentException("Cannot register as system proxy when using reverse mode");
                }

                proxyStartUpSetting.SetReverseMode(true);

                if (modeReversePort != null) {
                    proxyStartUpSetting.SetReverseModeForcedPort(modeReversePort.Value);
                }
            }

            if (proxyMode == ProxyMode.ReversePlain) {
                if (registerAsSystemProxy) {
                    throw new ArgumentException("Cannot register as system proxy when using reverse mode");
                }

                proxyStartUpSetting.SetReverseMode(true);
                proxyStartUpSetting.SetReverseModePlainHttp(true);

                if (modeReversePort != null) {
                    proxyStartUpSetting.SetReverseModeForcedPort(modeReversePort.Value);
                }
            }

            if (proxyBasicAuthCredential != null) {
                proxyStartUpSetting.SetProxyAuthentication(
                    ProxyAuthentication.Basic(proxyBasicAuthCredential.UserName, proxyBasicAuthCredential.Password));
            }

            if (skipRemoteCertificateValidation) {
                proxyStartUpSetting.SetSkipRemoteCertificateValidation(true);
            }

            var finalListenInterfaces = listenInterfaces.ToList();

            if (listenLocalHost) {
                finalListenInterfaces.Clear();
                finalListenInterfaces.Add(new IPEndPoint(IPAddress.Loopback, 44344));
                finalListenInterfaces.Add(new IPEndPoint(IPAddress.IPv6Loopback, 44344));
            }

            if (listenAnyInterfaces) {
                finalListenInterfaces.Clear();
                finalListenInterfaces.Add(new IPEndPoint(IPAddress.Any, 44344));
                finalListenInterfaces.Add(new IPEndPoint(IPAddress.IPv6Any, 44344));
            }

            foreach (var item in finalListenInterfaces) {
                proxyStartUpSetting.AddBoundAddress(item);
            }

            var archivingPolicy = dumpDirectory == null
                ? ArchivingPolicy.None
                : ArchivingPolicy.CreateFromDirectory(dumpDirectory);

            if (outFileInfo != null && archivingPolicy.Type == ArchivingPolicyType.None) {
                archivingPolicy = ArchivingPolicy.CreateFromDirectory(TempDumpDirectory);
            }

            if (certFile != null) {
                try {
                    var cert = Certificate.LoadFromPkcs12(
                        certFile.FullName,
                        certPassword ?? string.Empty!);

                    proxyStartUpSetting.SetCaCertificate(cert);
                }
                catch (Exception ex) {
                    invocationContext.BindingContext.Console.WriteLine($"Error while reading cert-file : {ex.Message}");
                    invocationContext.ExitCode = 1;

                    return;
                }
            }

            var ruleContent = ruleStdin
                ? invocationContext.BindingContext.Console is OutputConsole oc
                    ? oc.StandardInputContent
                    : await Console.In.ReadToEndAsync(cancellationToken)
                : null;

            if (ruleContent == null && ruleFile == null) {
                // Try to find default rule file on current directory
                ruleFile = DefaultRuleFileHelper.FindDefaultRuleFile();
            }

            if (ruleContent == null && ruleFile != null) {
                if (!ruleFile.Exists) {
                    throw new FileNotFoundException($"File not found : {ruleFile.FullName}");
                }

                ruleContent = File.ReadAllText(ruleFile.FullName);
            }

            if (ruleContent != null) {
                try {
                    var ruleConfigParser = new RuleConfigParser();

                    var ruleSet = ruleConfigParser.TryGetRuleSetFromYaml(ruleContent,
                        out var errors);

                    if (ruleSet == null && errors!.Any()) {
                        throw new ArgumentException(string.Join("\r\n", errors!.Select(s => s.Message)));
                    }

                    if (ruleSet != null) {
                        proxyStartUpSetting.AddAlterationRules(ruleSet.Rules.SelectMany(s => s.GetAllRules()));
                    }
                }
                catch (Exception ex) {
                    invocationContext.BindingContext.Console.WriteLine($"Error while reading rule file : {ex.Message}");
                    invocationContext.ExitCode = 1;

                    return;
                }
            }

            proxyStartUpSetting.SetArchivingPolicy(archivingPolicy);
            proxyStartUpSetting.SetAutoInstallCertificate(installCert);
            proxyStartUpSetting.SetSkipGlobalSslDecryption(skipDecryption);
            proxyStartUpSetting.SetDisableCertificateCache(noCertCache);
            // When FLUXZY_SUDO_PASSWORD_FILE is set we can't capture in-process (the current
            // process has no caps — the whole point of the file is to sudo the child). Force
            // out-of-proc so the fluxzynetcap helper gets spawned under sudo.
            proxyStartUpSetting.OutOfProcCapture = outOfProcCapture
                || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FLUXZY_SUDO_PASSWORD_FILE"));
            proxyStartUpSetting.UseBouncyCastle = bouncyCastle;
            proxyStartUpSetting.SetEnableProcessTracking(enableProcessTracking);
            proxyStartUpSetting.SetIncludeAndroidEmulatorHost(!noAndroidEmulator);
            proxyStartUpSetting.SetServeH2(serveH2);
            proxyStartUpSetting.SetRecoverHostNameFromSni(recoverHostNameFromSni);
            proxyStartUpSetting.SetEnableDiscoveryService(enableDiscovery);
            proxyStartUpSetting.SetSkipInternalRules(skipInternalRules);

            if (protoDirectories != null) {
                foreach (var dir in protoDirectories) {
                    proxyStartUpSetting.AddProtoDirectory(dir);
                }
            }

            var certificateProvider = new CertificateProvider(proxyStartUpSetting.CaCertificate,
                noCertCache ? new InMemoryCertificateCache() : new FileSystemCertificateCache(proxyStartUpSetting));

            proxyStartUpSetting.CaptureRawPacket = includeTcpDump;

            var uaParserProvider = parseUserAgent ? new UaParserUserAgentInfoProvider() : null;
            var systemProxyManager = new SystemProxyRegistrationManager(new NativeProxySetterManager().Get());

            using var loggerFactory = CreateTraceLoggerFactory(traceMode);

            // Removed last, after packing: a missing ready file means the session is fully over
            ReadyFile? readyFile = null;

            try {

            // Scope owns the out-of-proc capture subprocess lifetime. It must be disposed
            // BEFORE PackDirectoryToFile runs so the subprocess closes its pcapng FileStreams
            // and flushes all buffered packet data to disk; otherwise small captures can sit
            // in the 4 KB FileStream buffer and the packager's Length==0 skip drops them.
            await using (var scope = new ProxyScope(() => new FluxzyNetOutOfProcessHost(), a => new OutOfProcessCaptureContext(a))) {

            if (!ValidateSetting(invocationContext, proxyStartUpSetting)) {
                invocationContext.ExitCode = 1;

                return;
            }

            await using (var tcpConnectionProvider = proxyStartUpSetting.CaptureRawPacket
                             ? await CapturedTcpConnectionProvider.Create(scope, proxyStartUpSetting.OutOfProcCapture)
                             : ITcpConnectionProvider.Default) {
                await using (var proxy = new Proxy(proxyStartUpSetting, certificateProvider,
                                 new DefaultCertificateAuthorityManager(), tcpConnectionProvider, uaParserProvider,
                                 externalCancellationSource: linkedTokenSource,
                                 loggerFactory: loggerFactory)) {


                    var endPoints = proxy.Run();

                    invocationContext.BindingContext.Console
                                     .WriteLine($"Listen on {string.Join(", ", endPoints.Select(s => s))}");

                    if (FluxzySharedSetting.BrotliAutoDisabled) {
                        invocationContext.Console.Error.WriteLine(FluxzySharedSetting.BrotliAutoDisabledMessage);
                    }

                    if (registerAsSystemProxy) {
                        var setting = await systemProxyManager.Register(endPoints, proxyStartUpSetting);

                        invocationContext.Console.Out.WriteLine(
                            $"Registered as system proxy on {setting.BoundHost}:{setting.ListenPort}");
                    }

                    if (readyFileInfo != null) {
                        readyFile = ReadyFile.Write(readyFileInfo, _instanceIdentifier, endPoints,
                            proxyStartUpSetting, outFileInfo);
                    }

                    if (prettyOutput)
                    {
                        await using var renderer = new PrettyOutputRenderer(
                            proxyStartUpSetting, prettyMaxRows, cancellationToken);
                        renderer.SubscribeToProxy(proxy);

                        try
                        {
                            await renderer.RunAsync();
                        }
                        catch (OperationCanceledException) {
                        }
                        finally {
                            renderer.UnsubscribeFromProxy(proxy);
                            if (registerAsSystemProxy) {
                                try {
                                    await systemProxyManager.UnRegister();
                                }
                                catch (Exception ex) {
                                    invocationContext.Console.Error.WriteLine(
                                        $"Failed to unregister as system proxy : {ex.Message}");
                                }

                                invocationContext.Console.Out.WriteLine("Unregistered as system proxy");
                            }
                        }
                    }
                    else
                    {
                        invocationContext.Console.Out.WriteLine("Ready to process connections, Ctrl+C to exit.");

                        try
                        {
                            await Task.Delay(-1, cancellationToken);
                        }
                        catch (OperationCanceledException) {
                        }
                        finally {
                            if (registerAsSystemProxy) {
                                try {
                                    await systemProxyManager.UnRegister();
                                }
                                catch (Exception ex) {
                                    invocationContext.Console.Error.WriteLine(
                                        $"Failed to unregister as system proxy : {ex.Message}");
                                }

                                invocationContext.Console.Out.WriteLine("Unregistered as system proxy");
                            }
                        }
                    }
                }
            }

            } // scope dispose: subprocess exits, pcapng FileStreams closed + flushed

            invocationContext.Console.Out.WriteLine("Proxy ended, gracefully");

            if (outFileInfo != null) {
                invocationContext.Console.WriteLine($"Packing output to {outFileInfo.Name} ...");

                outFileInfo.Directory?.Create();

                await PackDirectoryToFile(
                    new DirectoryInfo(proxyStartUpSetting.ArchivingPolicy.Directory!),
                    outFileInfo.FullName);

                invocationContext.Console.WriteLine("Packing output done.");
            }

            }
            finally {
                readyFile?.Dispose();
            }
        }

        private static ILoggerFactory? CreateTraceLoggerFactory(TraceMode traceMode)
        {
            if (traceMode == TraceMode.None) {
                return null;
            }

            var minimumLevel = traceMode == TraceMode.Deep ? LogLevel.Trace : LogLevel.Debug;

            return LoggerFactory.Create(builder => {
                builder.SetMinimumLevel(minimumLevel);
                builder.AddFilter("Fluxzy", minimumLevel);
                builder.AddSimpleConsole(options => {
                    options.SingleLine = true;
                    options.TimestampFormat = "HH:mm:ss.fff ";
                });
            });
        }

        private static bool ValidateSetting(InvocationContext invocationContext, FluxzySetting proxyStartUpSetting)
        {
            var validationResults = AggregateFluxzySettingAnalyzer.Instance.Validate(proxyStartUpSetting).ToList();

            if (validationResults.Any()) {
                foreach (var validationResult in validationResults) {
                    invocationContext.Console.WriteValidationResult(validationResult);
                }

                if (validationResults.Any(v => v.Level == ValidationRuleLevel.Fatal)) {
                    return false;
                }
            }

            return true;
        }

        private async Task PackDirectoryToFile(DirectoryInfo dInfo, string outFileName)
        {
            var packager = Packagers.FirstOrDefault(p => p.ShouldApplyTo(outFileName));

            if (packager == null) {
                throw new ArgumentException(
                    "Could not infer file format from output extension. Currently supported extension are : fxzy, har and saz");
            }

            await using var outStream = File.Create(outFileName);
            await packager.Pack(dInfo.FullName, outStream, null);
        }
    }

    internal static class DefaultRuleFileHelper
    {
        public static readonly string[] DefaultRuleFileNames = { "fluxzy-rule.yaml", "fluxzy-rule.yml" };

        public static FileInfo? FindDefaultRuleFile()
        {
            foreach (var item in DefaultRuleFileNames) {
                var file = new FileInfo(item);

                if (file.Exists) {
                    return file;
                }
            }

            return null;
        }
    }
}
