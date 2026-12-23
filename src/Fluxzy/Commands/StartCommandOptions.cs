// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.CommandLine;
using System.CommandLine.Parsing;
using System.IO;
using System.Linq;
using System.Net;
using Fluxzy.Utils;

namespace Fluxzy.Cli.Commands
{
    public static class StartCommandOptions
    {
        public static Option CreateListenInterfaceOption(int defaultPort = 44344)
        {
            var listenInterfaceOption = new Option<List<IPEndPoint>>(
                "--listen-interface",
                description:
                "Set up the binding addresses. " +
                (defaultPort == 0
                    ? "Default value is \"127.0.0.1:0\" which will listen to localhost on a port assigned by the OS. "
                    : $"Default value is \"127.0.0.1:{defaultPort}\" which will listen to localhost on port {defaultPort}. ") +
                "0.0.0.0 to listen on all interface with the default port. Use port 0 to let OS assign a random available port." +
                " Accepts multiple values.",
                isDefault: true,
                parseArgument: result => {
                    var listResult = new List<IPEndPoint>();

                    foreach (var token in result.Tokens) {
                        if (!AuthorityUtility.TryParseIp(token.Value, out var ipAddress, out var port)) {
                            result.ErrorMessage = $"Invalid listen value address {token.Value}";

                            return null!;
                        }

                        listResult.Add(new IPEndPoint(ipAddress!, port));
                    }

                    return listResult;
                }
            );

            listenInterfaceOption.AddAlias("-l");
            listenInterfaceOption.SetDefaultValue(new List<IPEndPoint> { new(IPAddress.Loopback, defaultPort) });
            listenInterfaceOption.Arity = ArgumentArity.OneOrMore;

            return listenInterfaceOption;
        }

        public static Option CreateOutputFileOption()
        {
            var option = new Option<FileInfo?>(
                "--output-file",
                description: "Output the captured traffic to an archive file",
                parseArgument: result => new FileInfo(result.Tokens.First().Value));

            option.AddAlias("-o");
            option.Arity = ArgumentArity.ExactlyOne;
            option.SetDefaultValue(null);

            return option;
        }

        public static Option CreateReadyFileOption()
        {
            var option = new Option<FileInfo?>(
                "--ready-file",
                description: "Write a JSON file once the proxy accepts connections, holding the process id, " +
                             "the listen endpoints, the output paths and the paths of the root CA exported as PEM " +
                             "(alone, and appended to the system root certificates). " +
                             "The file is removed when the session is over. " +
                             "`fluxzy stop <ready-file>` ends the session from another process",
                parseArgument: result => new FileInfo(result.Tokens.First().Value));

            option.Arity = ArgumentArity.ExactlyOne;
            option.SetDefaultValue(null);

            return option;
        }

        public static Option CreateWatchRulesOption()
        {
            var option = new Option<bool>(
                "--watch-rules",
                "Apply the rule file again each time it changes, without restarting. " +
                "A file that is not valid leaves the current rules in place. " +
                "The file of --tls-client-db is read again the same way");

            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option CreateNdJsonOption()
        {
            var option = new Option<bool>(
                "--ndjson",
                "Print one JSON object per completed exchange on stdout (newline delimited), with the schema " +
                "of `dissect --ndjson`. Status messages go to stderr. Body lengths are present only when the " +
                "session is archived (-d or -o)");

            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option CreateTimeoutOption()
        {
            var option = new Option<int?>(
                "--timeout",
                description: "End the session after this many seconds",
                parseArgument: result => ParsePositiveSeconds(result));

            option.Arity = ArgumentArity.ExactlyOne;
            option.SetDefaultValue(null);

            return option;
        }

        public static Option CreateIdleTimeoutOption()
        {
            var option = new Option<int?>(
                "--idle-timeout",
                description: "End the session when no exchange is in progress and none happened for " +
                             "this many seconds",
                parseArgument: result => ParsePositiveSeconds(result));

            option.Arity = ArgumentArity.ExactlyOne;
            option.SetDefaultValue(null);

            return option;
        }

        private static int? ParsePositiveSeconds(ArgumentResult result)
        {
            var rawValue = result.Tokens.First().Value;

            if (!int.TryParse(rawValue, out var seconds) || seconds <= 0) {
                result.ErrorMessage = $"Invalid duration `{rawValue}`, a positive number of seconds is expected";

                return null;
            }

            return seconds;
        }

        public static Option CreateDumpToFolderOption()
        {
            var option = new Option<DirectoryInfo>(
                "--dump-folder",
                "Output the captured traffic to folder");

            option.AddAlias("-d");

            return option;
        }

        public static Option CreateSystemProxyOption()
        {
            var option = new Option<bool>(
                "--system-proxy",
                "Try to register fluxzy as system proxy when started");

            option.AddAlias("-sp");
            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option CreateTcpDumpOption()
        {
            var option = new Option<bool>(
                "--include-dump",
                "Include tcp dumps on captured output");

            option.AddAlias("-c");
            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option CreateSkipSslOption()
        {
            var option = new Option<bool>(
                "--skip-ssl-decryption",
                "Disable ssl traffic decryption");

            option.AddAlias("-ss");
            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option CreateSkipInternalRulesOption()
        {
            var option = new Option<bool>(
                "--skip-internal-rules",
                "Do not add Fluxzy's built-in rules (welcome page, /ca certificate endpoint)");

            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option CreateListenLocalhost()
        {
            var option = new Option<bool>(
                "--llo",
                "Listen on localhost address with default port. Same as -l 127.0.0.1/44344");

            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option CreateListToAllInterfaces()
        {
            var option = new Option<bool>(
                "--lany",
                "Listen on all interfaces with default port (44344)");

            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option CreateBouncyCastleOption()
        {
            var option = new Option<bool>(
                "--bouncy-castle",
                "Use Bouncy Castle as SSL/TLS provider for every connection to a remote. Without it, only the " +
                "connections that present a TLS fingerprint (impersonation, mirror) go through Bouncy Castle");

            option.AddAlias("-b");
            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option CreatePlatformAeadOption()
        {
            var option = new Option<bool>(
                "--platform-aead",
                "With --bouncy-castle, encrypt and decrypt AES-GCM and ChaCha20-Poly1305 records with the " +
                "platform crypto provider instead of Bouncy Castle");

            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option CreateSkipCertInstallOption()
        {
            var option = new Option<bool>(
                "--install-cert",
                "Install root CA in current cert store if absent (require higher privilege)");

            option.AddAlias("-i");
            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option CreateSkipRemoteCertificateValidation()
        {
            var option = new Option<bool>(
                "--insecure",
                "Skip remote certificate validation globally. Use `SkipRemoteCertificateValidationAction` for specific host only");

            option.AddAlias("-k");
            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option<ProxyMode> CreateReverseProxyMode()
        {
            var possibleValues = string.Join(", ",
                Enum.GetNames(typeof(ProxyMode)));

            var option = new Option<ProxyMode>(
                "--mode",
                result => {
                    var value = result.Tokens.FirstOrDefault()?.Value;

                    if (value == null) {
                        result.ErrorMessage = "Invalid proxy mode value";

                        return default;
                    }

                    if (!Enum.TryParse<ProxyMode>(value, true, out var finalResult)
                        || (int) finalResult == 0) {
                        result.ErrorMessage = $"Invalid proxy mode value. Possible values are: {possibleValues}";

                        return default;
                    }

                    return finalResult;
                }
            );

            option.Description =
                "Set proxy mode";

            option.SetDefaultValue(ProxyMode.Regular);
            option.Arity = ArgumentArity.ExactlyOne;
            option.AllowMultipleArgumentsPerToken = false;

            return option;
        }

        public static Option<int?> CreateReverseProxyModePortOption()
        {
            var option = new Option<int?>(
                "--mode-reverse-port",
                "Set the remote authority port when --mode ReverseSecure or --mode ReversePlain is set");

            option.SetDefaultValue(null);
            option.Arity = ArgumentArity.ExactlyOne;

            return option;
        }

        public static Option CreateNoCertCacheOption()
        {
            var option = new Option<bool>(
                "--no-cert-cache",
                "Don't cache generated certificate on file system");

            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option CreateUaParsingOption()
        {
            var option = new Option<bool>(
                "--parse-ua",
                "Parse user agent");

            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option CreateUser502Option()
        {
            var option = new Option<bool>(
                "--use-502",
                "Use 502 status code for upstream error instead of 528.");

            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option CreateOutOfProcCaptureOption()
        {
            var option = new Option<bool>(
                "--external-capture",
                "Indicates that the raw capture will be done by an external process");

            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option CreateCaptureLoopbackOption()
        {
            var option = new Option<bool>(
                "--capture-loopback",
                "Also capture raw packets on the loopback interface (requires --include-dump)");

            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option CreateCertificateFileOption()
        {
            var option = new Option<FileInfo>(
                "--cert-file",
                "Substitute the default CA certificate with a compatible PKCS#12 (p12, pfx) root CA certificate for SSL decryption");

            option.Arity = ArgumentArity.ExactlyOne;

            return option;
        }

        public static Option CreateCertificatePasswordOption()
        {
            var option = new Option<string>(
                "--cert-password",
                "Set the password of certfile if any");

            option.Arity = ArgumentArity.ExactlyOne;

            return option;
        }

        public static Option CreateProxyBuffer()
        {
            var option = new Option<int?>(
                "--request-buffer",
                "Set the default request buffer"
            );

            option.Arity = ArgumentArity.ExactlyOne;
            option.SetDefaultValue(null);

            return option;
        }

        public static Option CreateMaxConnectionPerHost()
        {
            var option = new Option<int>(
                "--max-upstream-connection",
                "Maximum connection per upstream host"
            );

            option.Arity = ArgumentArity.ExactlyOne;
            option.SetDefaultValue(FluxzySharedSetting.MaxConnectionPerHost);

            return option;
        }

        public static Option CreateProxyAuthenticationOption()
        {
            var option = new Option<NetworkCredential?>(
                "--proxy-auth-basic",
                result => {
                    var value = result.Tokens.FirstOrDefault()?.Value;

                    if (value == null) {
                        result.ErrorMessage = "Credentials must be provided.";

                        return default;
                    }

                    var arrayCredentials = value.Split(':');

                    if (arrayCredentials.Length == 1) {
                        result.ErrorMessage = "Username and password must be separated by with column.";

                        return default;
                    }

                    if (arrayCredentials.Length > 2) {
                        result.ErrorMessage =
                            "Provided credentials contains multiple columns. Use %3A for column in username or password.";

                        return default;
                    }

                    var username = WebUtility.UrlDecode(arrayCredentials[0]);
                    var password = WebUtility.UrlDecode(arrayCredentials[1]);

                    return new NetworkCredential(username, password);
                }
            );

            option.Description =
                "Require a basic authentication. Username and password shall be provided in this format: username:password." +
                " Values can be provided in a percent encoded format.";

            option.Arity = ArgumentArity.ExactlyOne;
            option.SetDefaultValue(null);

            return option;
        }

        public static Option CreateRuleFileOption()
        {
            var option = new Option<FileInfo>(
                "--rule-file",
                "Use a fluxzy rule file. See more at : https://www.fluxzy.io/resources/documentation/the-rule-file");

            option.AddAlias("-r");
            option.Arity = ArgumentArity.ExactlyOne;

            return option;
        }

        public static Option CreateCounterOption()
        {
            var option = new Option<int?>(
                "--max-capture-count",
                "Exit after a specified count of exchanges");

            option.AddAlias("-n");
            option.SetDefaultValue(null);
            option.Arity = ArgumentArity.ExactlyOne;

            return option;
        }

        public static Option CreateRuleStdinOption()
        {
            var option = new Option<bool>(
                "--rule-stdin",
                "Read rule from stdin");

            option.AddAlias("-R");
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option CreateEnableProcessTrackingOption()
        {
            var option = new Option<bool>(
                "--enable-process-tracking",
                "Enable tracking of the local process that initiated each request. " +
                "Only works for connections originating from localhost.");

            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option CreateNoAndroidEmulatorOption()
        {
            var option = new Option<bool>(
                "--no-android-emulator",
                "Disable inclusion of Android emulator host (10.0.2.2) in self detection. " +
                "By default, Fluxzy considers 10.0.2.2 as a local address for Android emulator compatibility.");

            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option CreatePrettyOutputOption()
        {
            var option = new Option<bool>(
                "--pretty",
                "Enable interactive pretty output with live exchange table and statistics panel");

            option.AddAlias("-p");
            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option CreatePrettyMaxRowsOption()
        {
            var option = new Option<int>(
                "--pretty-max-rows",
                "Maximum number of exchanges to keep in the pretty output buffer");

            option.SetDefaultValue(2000);
            option.Arity = ArgumentArity.ExactlyOne;

            return option;
        }

        public static Option CreateServeH2Option()
        {
            var option = new Option<bool>(
                "--serve-h2",
                "Enable HTTP/2 on the proxy's client-facing (downstream) side. " +
                "When enabled, clients that support HTTP/2 over TLS will use it to communicate with the proxy.");

            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option CreateRecoverHostNameFromSniOption()
        {
            var option = new Option<bool>(
                "--recover-host-from-sni",
                "When the connection target is an IP address (typically full-system or SOCKS5 " +
                "capture), read the host name from the TLS SNI and use it to name the generated " +
                "certificate, the recorded host and the upstream SNI. The original IP is kept for " +
                "the upstream connection, so no extra DNS resolution is performed.");

            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option CreateProtoDirectoryOption()
        {
            var option = new Option<List<string>>(
                "--proto-dir",
                "Directories containing .proto files for gRPC/protobuf decoding. Accepts multiple values.");

            option.Arity = ArgumentArity.OneOrMore;
            option.AllowMultipleArgumentsPerToken = true;
            option.SetDefaultValue(new List<string>());

            return option;
        }

        public static Option CreateEnableDiscoveryOption()
        {
            var option = new Option<bool>(
                "--enable-discovery",
                "Enable mDNS discovery service to announce the proxy on the local network. " +
                "Allows clients to discover the proxy automatically.");

            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option CreateMirrorFingerprintOption()
        {
            var option = new Option<bool>(
                "--mirror-fingerprint",
                "Present the TLS and HTTP/2 fingerprints of each client to the remote: the connection to the " +
                "remote is opened with the ClientHello the client sent to fluxzy, so the remote sees the JA3 " +
                "and JA4 of the client, and its HTTP/2 connection opens as the one of the client did. HTTP/2 is " +
                "then offered to clients without --serve-h2. Same as `MirrorClientFingerprintAction` on every " +
                "exchange, placed before the rules of the rule file");

            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option<FingerprintMirrorPolicy> CreateMirrorPolicyOption()
        {
            var option = new Option<FingerprintMirrorPolicy>(
                "--mirror-policy",
                result => {
                    var value = result.Tokens.First().Value;

                    if (TryParseMirrorPolicy(value, out var policy)) {
                        return policy;
                    }

                    result.ErrorMessage = $"Invalid mirror policy '{value}'. Expected: best-effort or exact.";

                    return FingerprintMirrorPolicy.BestEffort;
                });

            option.Description =
                "What a mirrored fingerprint does with what the client offers and fluxzy cannot negotiate. " +
                "best-effort leaves it out: a handshake never fails because of the mirror, but the JA4 seen " +
                "by the remote may differ. exact offers it as the client did: the exchange is answered " +
                "with a 528 when the handshake fails because of it. The same for HTTP/2, where fluxzy " +
                "cannot honour server push and frames above 128 KB: best-effort announces push as disabled " +
                "and a lower frame size, exact announces what the client did";

            option.ArgumentHelpName = "best-effort|exact";
            option.AddCompletions("best-effort", "exact");
            option.SetDefaultValue(FingerprintMirrorPolicy.BestEffort);
            option.Arity = ArgumentArity.ExactlyOne;

            return option;
        }

        /// <summary>
        /// Reads a mirror policy as the command line writes it (best-effort, exact) or as
        /// a rule file and the settings name it (BestEffort, Exact)
        /// </summary>
        internal static bool TryParseMirrorPolicy(string value, out FingerprintMirrorPolicy policy)
        {
            var name = value.Replace("-", string.Empty).Replace("_", string.Empty);

            foreach (var candidate in Enum.GetValues<FingerprintMirrorPolicy>()) {
                if (string.Equals(candidate.ToString(), name, StringComparison.OrdinalIgnoreCase)) {
                    policy = candidate;

                    return true;
                }
            }

            policy = default;

            return false;
        }

        public static Option CreateTlsClientDatabaseOption()
        {
            var option = new Option<FileInfo?>(
                "--tls-client-db",
                "Add the entries of a file to the TLS clients that `TlsClientNameFilter` knows by name. " +
                "One entry per line: `ja4;name;platform;version;h2`, where platform, version and h2 are optional. " +
                "h2 is the HTTP/2 fingerprint of the client with its settings separated by a comma, as " +
                "`1:65536,2:0,4:6291456,6:262144|15663105|0|m,a,s,p`. A line that starts with # is a comment");

            option.Arity = ArgumentArity.ExactlyOne;
            option.SetDefaultValue(null);

            return option;
        }

        public static Option CreateNoBuiltInTlsClientsOption()
        {
            var option = new Option<bool>(
                "--no-builtin-tls-clients",
                "With --tls-client-db, know only the TLS clients of the file, without the ones shipped " +
                "with fluxzy");

            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option CreateCollectFingerprintOption()
        {
            var option = new Option<bool>(
                "--collect-fingerprint",
                "Read the TLS fingerprint of every client, so that each captured exchange holds the JA4 of " +
                "its client (`clientJa4`), and its HTTP/2 fingerprint (`clientH2Fingerprint`) when the client " +
                "speaks HTTP/2 to fluxzy. Without it, a fingerprint is read only when a rule uses it");

            option.SetDefaultValue(false);
            option.Arity = ArgumentArity.Zero;

            return option;
        }

        public static Option<TraceMode> CreateTraceOption()
        {
            var option = new Option<TraceMode>(
                "--trace",
                result => {
                    if (result.Tokens.Count == 0) {
                        return TraceMode.Debug;
                    }

                    var value = result.Tokens.First().Value;

                    if (string.Equals(value, "deep", StringComparison.OrdinalIgnoreCase)) {
                        return TraceMode.Deep;
                    }

                    if (string.Equals(value, "debug", StringComparison.OrdinalIgnoreCase)) {
                        return TraceMode.Debug;
                    }

                    result.ErrorMessage = $"Invalid trace value '{value}'. Expected: deep (or omit value for debug).";

                    return TraceMode.None;
                });

            option.AddAlias("-t");
            option.Description =
                "Emit Fluxzy diagnostic logs to the console. " +
                "Without a value, logs at Debug level. Use '-t deep' for verbose (Trace) level.";
            option.SetDefaultValue(TraceMode.None);
            option.Arity = ArgumentArity.ZeroOrOne;

            return option;
        }
    }
}
