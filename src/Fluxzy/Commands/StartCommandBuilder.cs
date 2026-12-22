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
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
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

                var path = Path.Combine(Path.GetTempPath(), "fluxzy.cli", _instanceIdentifier);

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
            command.AddOption(StartCommandOptions.CreateWatchRulesOption());
            command.AddOption(StartCommandOptions.CreateNdJsonOption());
            command.AddOption(StartCommandOptions.CreateTimeoutOption());
            command.AddOption(StartCommandOptions.CreateIdleTimeoutOption());

            command.SetHandler(context => Run(context, cancellationToken));

            return command;
        }

        public Task Run(InvocationContext invocationContext, CancellationToken processToken)
        {
            return RunSession(invocationContext, processToken, new CaptureSessionOptions());
        }

        /// <summary>
        /// Builds the proxy from the options of the invoked command, runs it until
        /// <paramref name="sessionOptions"/> body ends or the session is cancelled, then packs the output.
        /// Options that the invoked command does not declare take their default value.
        /// </summary>
        internal async Task RunSession(
            InvocationContext invocationContext, CancellationToken processToken,
            CaptureSessionOptions sessionOptions)
        {
            var console = invocationContext.Console;
            var ndJson = invocationContext.ValueOrDefault<bool>("ndjson");

            // The exchanges take stdout
            var statusOutput = ndJson ? StatusOutput.StandardError : sessionOptions.StatusOutput;

            // Status messages leave stdout when it belongs to something else. The startup
            // diagnostics that start has always printed on stdout follow them, except that
            // they are never dropped.
            var status = statusOutput switch {
                StatusOutput.StandardOutput => console.Out,
                StatusOutput.StandardError => console.Error,
                _ => NullStreamWriter.Instance
            };

            var diagnostic = statusOutput == StatusOutput.StandardOutput
                ? console.Out
                : console.Error;

            var proxyStartUpSetting = FluxzySetting.CreateDefault();

            var listenInterfaces = invocationContext.Value<List<IPEndPoint>>("listen-interface");
            var listenLocalHost = invocationContext.ValueOrDefault<bool>("llo");
            var listenAnyInterfaces = invocationContext.ValueOrDefault<bool>("lany");
            var outFileInfo = invocationContext.Value<FileInfo?>("output-file");
            var dumpDirectory = invocationContext.Value<DirectoryInfo?>("dump-folder");
            var registerAsSystemProxy = invocationContext.ValueOrDefault<bool>("system-proxy");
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
            var platformAead = invocationContext.ValueOrDefault<bool>("platform-aead");
            var requestBuffer = invocationContext.Value<int?>("request-buffer");
            var maxConnectionPerHost = invocationContext.Value<int>("max-upstream-connection");
            var count = invocationContext.ValueOrDefault<int?>("max-capture-count");
            var use502 = invocationContext.Value<bool>("use-502");
            var proxyMode = invocationContext.ValueOrDefault<ProxyMode>("mode");
            var modeReversePort = invocationContext.ValueOrDefault<int?>("mode-reverse-port");
            var proxyBasicAuthCredential = invocationContext.Value<NetworkCredential?>("proxy-auth-basic");
            var enableProcessTracking = invocationContext.Value<bool>("enable-process-tracking");
            var noAndroidEmulator = invocationContext.Value<bool>("no-android-emulator");
            var prettyOutput = invocationContext.ValueOrDefault<bool>("pretty");
            var prettyMaxRows = invocationContext.ValueOrDefault<int>("pretty-max-rows");
            var serveH2 = invocationContext.Value<bool>("serve-h2");
            var recoverHostNameFromSni = invocationContext.Value<bool>("recover-host-from-sni");
            var enableDiscovery = invocationContext.ValueOrDefault<bool>("enable-discovery");
            var protoDirectories = invocationContext.Value<List<string>>("proto-dir");
            var traceMode = invocationContext.Value<TraceMode>("trace");
            var skipInternalRules = invocationContext.Value<bool>("skip-internal-rules");
            var readyFileInfo = invocationContext.ValueOrDefault<FileInfo?>("ready-file");
            var watchRules = invocationContext.ValueOrDefault<bool>("watch-rules");
            var timeout = invocationContext.Value<int?>("timeout");
            var idleTimeout = invocationContext.Value<int?>("idle-timeout");
            var mirrorFingerprint = invocationContext.ValueOrDefault<bool>("mirror-fingerprint");
            var mirrorPolicy = invocationContext.ValueOrDefault<FingerprintMirrorPolicy>("mirror-policy");
            var collectFingerprint = invocationContext.ValueOrDefault<bool>("collect-fingerprint");
            var tlsClientFileInfo = invocationContext.ValueOrDefault<FileInfo?>("tls-client-db");
            var noBuiltInTlsClients = invocationContext.ValueOrDefault<bool>("no-builtin-tls-clients");

            FluxzySharedSetting.Use528 = !use502;

            if (captureLoopback)
                FluxzySharedSetting.CaptureLoopbackTraffic = true;

            if (platformAead)
                FluxzySharedSetting.BouncyCastleUsePlatformAead = true;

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

            var implicitDumpDirectory = outFileInfo != null && archivingPolicy.Type == ArchivingPolicyType.None;

            if (implicitDumpDirectory) {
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
                    diagnostic.WriteLine($"Error while reading cert-file : {ex.Message}");
                    invocationContext.ExitCode = 1;

                    return;
                }
            }

            var ruleContent = ruleStdin
                ? console is OutputConsole oc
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

            if (mirrorFingerprint && skipDecryption) {
                console.Error.WriteLine(
                    "--mirror-fingerprint cannot be used with --skip-ssl-decryption: fluxzy opens no TLS " +
                    "connection to the remote when it does not decrypt");

                invocationContext.ExitCode = 1;

                return;
            }

            if (noBuiltInTlsClients && tlsClientFileInfo == null) {
                console.Error.WriteLine("--no-builtin-tls-clients needs --tls-client-db");
                invocationContext.ExitCode = 1;

                return;
            }

            var tlsClientFile = tlsClientFileInfo == null
                ? null
                : new TlsClientDatabaseFile(tlsClientFileInfo, !noBuiltInTlsClients);

            if (tlsClientFile != null) {
                try {
                    proxyStartUpSetting.SetTlsClientDatabase(tlsClientFile.Load());
                }
                catch (Exception ex) when (TlsClientDatabaseFile.IsLoadError(ex)) {
                    diagnostic.WriteLine($"Error while reading tls-client-db : {ex.Message}");
                    invocationContext.ExitCode = 1;

                    return;
                }
            }

            proxyStartUpSetting.SetFingerprintMirrorPolicy(mirrorPolicy);
            proxyStartUpSetting.SetCollectTlsClientFingerprint(collectFingerprint);

            // Ahead of the rules of the rule file: when two rules shape the ClientHello of an
            // exchange the last one decides, so the file has the last word over the option.
            IEnumerable<Rule> CreateOptionRules()
            {
                if (mirrorFingerprint) {
                    yield return new Rule(new MirrorClientFingerprintAction(), AnyFilter.Default);
                }
            }

            proxyStartUpSetting.AddAlterationRules(CreateOptionRules());

            if (ruleContent != null) {
                try {
                    proxyStartUpSetting.AddAlterationRules(RuleFileWatcher.Parse(ruleContent));
                }
                catch (Exception ex) {
                    diagnostic.WriteLine($"Error while reading rule file : {ex.Message}");
                    invocationContext.ExitCode = 1;

                    return;
                }
            }

            if (ndJson && prettyOutput) {
                console.Error.WriteLine("--ndjson cannot be used with --pretty");
                invocationContext.ExitCode = 1;

                return;
            }

            if (watchRules && (ruleStdin || ruleFile == null)) {
                console.Error.WriteLine(ruleStdin
                    ? "--watch-rules cannot be used with --rule-stdin"
                    : "--watch-rules needs a rule file: use --rule-file or put a fluxzy-rule.yaml " +
                      "in the working directory");

                invocationContext.ExitCode = 1;

                return;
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

            WarnIfEmbeddedCertificateTrusted(diagnostic);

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
                await using (var scope = new ProxyScope(() => new FluxzyNetOutOfProcessHost(),
                                 a => new OutOfProcessCaptureContext(a))) {
                    if (!ValidateSetting(status, diagnostic, console, proxyStartUpSetting)) {
                        invocationContext.ExitCode = 1;

                        return;
                    }

                    await using var tcpConnectionProvider = proxyStartUpSetting.CaptureRawPacket
                        ? await CapturedTcpConnectionProvider.Create(scope, proxyStartUpSetting.OutOfProcCapture)
                        : ITcpConnectionProvider.Default;

                    await using var proxy = new Proxy(proxyStartUpSetting, certificateProvider,
                        new DefaultCertificateAuthorityManager(), tcpConnectionProvider, uaParserProvider,
                        externalCancellationSource: linkedTokenSource,
                        loggerFactory: loggerFactory);

                    var endPoints = proxy.Run();

                    status.WriteLine($"Listen on {string.Join(", ", endPoints.Select(s => s))}");

                    if (FluxzySharedSetting.BrotliAutoDisabled) {
                        console.Error.WriteLine(FluxzySharedSetting.BrotliAutoDisabledMessage);
                    }

                    if (registerAsSystemProxy) {
                        var setting = await systemProxyManager.Register(endPoints, proxyStartUpSetting);

                        status.WriteLine($"Registered as system proxy on {setting.BoundHost}:{setting.ListenPort}");
                    }

                    if (readyFileInfo != null) {
                        readyFile = ReadyFile.Write(readyFileInfo, _instanceIdentifier, endPoints,
                            proxyStartUpSetting, outFileInfo);
                    }

                    await using var stopConditions = new SessionStopConditions(proxy, linkedTokenSource,
                        timeout == null ? null : TimeSpan.FromSeconds(timeout.Value),
                        idleTimeout == null ? null : TimeSpan.FromSeconds(idleTimeout.Value),
                        readyFileInfo == null ? null : SessionStopConditions.GetStopFilePath(readyFileInfo.FullName));

                    using var liveExchangeWriter = ndJson
                        ? new LiveExchangeWriter(proxy, console,
                            archivingPolicy.Type == ArchivingPolicyType.Directory ? archivingPolicy.Directory : null)
                        : null;

                    await using var ruleFileWatcher = watchRules
                        ? new RuleFileWatcher(proxy, ruleFile!, ruleContent!, CreateOptionRules, status,
                            console.Error)
                        : null;

                    await using var tlsClientFileWatcher = watchRules
                        ? tlsClientFile?.Watch(proxyStartUpSetting, status, console.Error)
                        : null;

                    try {
                        if (sessionOptions.Body != null) {
                            var session = new CaptureSession(proxy, endPoints, proxyStartUpSetting,
                                _instanceIdentifier, status, console.Error, () => stopConditions.StopReason);

                            await sessionOptions.Body(session, cancellationToken);
                        }
                        else if (prettyOutput) {
                            await using var renderer = new PrettyOutputRenderer(
                                proxyStartUpSetting, prettyMaxRows, cancellationToken);

                            renderer.SubscribeToProxy(proxy);

                            try {
                                await renderer.RunAsync();
                            }
                            finally {
                                renderer.UnsubscribeFromProxy(proxy);
                            }
                        }
                        else {
                            status.WriteLine("Ready to process connections, Ctrl+C to exit.");

                            await Task.Delay(-1, cancellationToken);
                        }
                    }
                    catch (OperationCanceledException) {
                    }
                    finally {
                        if (stopConditions.StopReason != null) {
                            status.WriteLine($"Stopping, {stopConditions.StopReason}");
                        }

                        if (registerAsSystemProxy) {
                            try {
                                await systemProxyManager.UnRegister();
                            }
                            catch (Exception ex) {
                                console.Error.WriteLine($"Failed to unregister as system proxy : {ex.Message}");
                            }

                            status.WriteLine("Unregistered as system proxy");
                        }
                    }
                } // scope dispose: subprocess exits, pcapng FileStreams closed + flushed

                status.WriteLine("Proxy ended, gracefully");

                if (outFileInfo != null) {
                    status.WriteLine($"Packing output to {outFileInfo.Name} ...");

                    outFileInfo.Directory?.Create();

                    await PackDirectoryToFile(
                        new DirectoryInfo(proxyStartUpSetting.ArchivingPolicy.Directory!),
                        outFileInfo.FullName);

                    status.WriteLine("Packing output done.");

                    if (implicitDumpDirectory) {
                        // Nobody was told about this directory, the archive is the only output
                        try {
                            TempDumpDirectory.Delete(true);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                        }
                    }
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

        private static void WarnIfEmbeddedCertificateTrusted(IStandardStreamWriter diagnostic)
        {
            if (new SystemEnvironmentProvider().EnvironmentVariableActive(EmbeddedCertificateWarning.DisableVariable)) {
                return;
            }

            try {
                using var embedded = FluxzySecurity.LoadEmbeddedCertificate();

                if (!new DefaultCertificateAuthorityManager().IsCertificateInstalled(embedded)) {
                    return;
                }

                diagnostic.WriteLine(
                    "WARNING: the fluxzy built-in root CA is trusted on this machine. Its private key is public: " +
                    "anyone can intercept the TLS traffic of this machine for as long as it stays trusted. " +
                    $"Remove it with `fluxzy cert uninstall {embedded.Thumbprint}`.");
            }
            catch (Exception) {
            }
        }

        private static bool ValidateSetting(
            IStandardStreamWriter status, IStandardStreamWriter diagnostic, IConsole console,
            FluxzySetting proxyStartUpSetting)
        {
            var validationResults = AggregateFluxzySettingAnalyzer.Instance.Validate(proxyStartUpSetting).ToList();

            if (validationResults.Any()) {
                foreach (var validationResult in validationResults) {
                    if (ReferenceEquals(diagnostic, console.Out)) {
                        console.WriteValidationResult(validationResult);
                    }
                    else {
                        // What is only informative is a status message, dropped with the others
                        var writer = validationResult.Level == ValidationRuleLevel.Information
                            ? status
                            : diagnostic;

                        writer.WriteLine(
                            $"[{validationResult.Level} {validationResult.SenderName}] {validationResult.Message}");
                    }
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
