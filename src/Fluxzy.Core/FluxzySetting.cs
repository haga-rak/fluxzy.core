// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Net;
using System.Security.Authentication;
using System.Text.Json.Serialization;
using Fluxzy.Certificates;
using Fluxzy.Core.ClientHello;
using Fluxzy.Rules;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Actions.HighLevelActions;
using Fluxzy.Rules.Filters;
using Fluxzy.Rules.Filters.RequestFilters;

namespace Fluxzy
{
    /// <summary>
    ///     The main configuration for starting a proxy instance
    /// </summary>
    public partial class FluxzySetting
    {
        private volatile TlsClientDatabase _tlsClientDatabase = TlsClientDatabase.BuiltIn;

        [JsonConstructor]
        public FluxzySetting()
        {
        }

        [JsonInclude]
        [Obsolete("Used only for serialization")]
        [EditorBrowsable(EditorBrowsableState.Never)]
        public List<Rule> InternalAlterationRules { get; internal set; } = new();

        /// <summary>
        ///     Proxy listen address
        /// </summary>
        [JsonInclude]
        public HashSet<ProxyBindPoint> BoundPoints { get; internal set; } = new();

        /// <summary>
        ///     Returns a friendly description of the bound points
        /// </summary>
        public string BoundPointsDescription =>
            string.Join(", ", BoundPoints
                              .OrderByDescending(d => d.Default)
                              .Select(s => $"[{s.EndPoint}]"));

        /// <summary>
        ///     Verbose mode
        /// </summary>
        public bool Verbose { get; internal set; }

        /// <summary>
        ///     Number of concurrent connection per host maintained by the connection pool excluding websocket connections. Default
        ///     value is 16.
        /// </summary>
        [JsonInclude]
        public int ConnectionPerHost { get; internal set; } = FluxzySharedSetting.MaxConnectionPerHost;

        /// <summary>
        ///     Maximum time fluxzy waits for an upstream `100 Continue` (or a final
        ///     response) after forwarding a request carrying `Expect: 100-continue`
        ///     before falling back to sending the request body. Default: 1 second
        ///     (matches .NET's `HttpClient.Expect100ContinueTimeout`).
        /// </summary>
        [JsonInclude]
        public TimeSpan ExpectContinueTimeout { get; internal set; } = TimeSpan.FromSeconds(1);

        /// <summary>
        ///     Maximum time fluxzy waits for an upstream connection to be fully established:
        ///     TCP connect, optional upstream proxy CONNECT and TLS handshake. When exceeded,
        ///     the attempt is aborted and a 528 with network error code `connection_timeout`
        ///     is returned. Zero, negative or
        ///     <see cref="System.Threading.Timeout.InfiniteTimeSpan"/> disables the timeout.
        ///     Default: 45 seconds.
        /// </summary>
        [JsonInclude]
        public TimeSpan ConnectionTimeout { get; internal set; } = TimeSpan.FromSeconds(45);

        /// <summary>
        ///     Maximum time fluxzy waits for the upstream response header after the request
        ///     has been fully sent. When exceeded, the upstream connection is aborted and a
        ///     528 with network error code `response_header_timeout` is returned. Zero,
        ///     negative or <see cref="System.Threading.Timeout.InfiniteTimeSpan"/> disables
        ///     the timeout. Default: 100 seconds (matches `HttpClient.Timeout`).
        /// </summary>
        [JsonInclude]
        public TimeSpan ResponseHeaderTimeout { get; internal set; } = TimeSpan.FromSeconds(100);

        /// <summary>
        ///     Maximum time fluxzy waits between two successive response body reads from the
        ///     upstream. When exceeded, the exchange is aborted (HTTP/1.1: the connection is
        ///     closed, HTTP/2: the stream is reset). Disabled by default because legitimate
        ///     streams can stay quiet for long periods (server-sent events, long polling).
        /// </summary>
        [JsonInclude]
        public TimeSpan ResponseBodyIdleTimeout { get; internal set; } = TimeSpan.Zero;

        /// <summary>
        ///     Ssl protocols for remote host connection
        /// </summary>
        [JsonInclude]
        public SslProtocols ServerProtocols { get; internal set; } =
#pragma warning disable SYSLIB0039
            SslProtocols.Tls
            | SslProtocols.Tls11
            | SslProtocols.Tls12
#if NETCOREAPP3_1_OR_GREATER
            | SslProtocols.Tls13
#endif
            ;
#pragma warning restore SYSLIB0039

        /// <summary>
        ///     The CA certificate used for decryption
        /// </summary>
        [JsonInclude]
        public Certificate CaCertificate { get; internal set; } = Certificate.UseDefault();

        /// <summary>
        ///     The default certificate cache directory. Setting this value helps improving performance because producing
        ///     root certificate on the fly is expensive.
        /// </summary>
        [JsonInclude]
        public string CertificateCacheDirectory { get; internal set; } = "%appdata%/.fluxzy/cert-caches";

        /// <summary>
        ///     When set to true, fluxzy will automatically install default certificate when starting.
        /// </summary>
        [JsonInclude]
        public bool AutoInstallCertificate { get; internal set; }

        /// <summary>
        ///     Check whether server certificate is valid. Default value is true
        /// </summary>
        [JsonInclude]
        public bool CheckCertificateRevocation { get; internal set; } = true;

        /// <summary>
        ///     Do not use certificate cache. Regenerate certificate whenever asked
        /// </summary>
        [JsonInclude]
        public bool DisableCertificateCache { get; internal set; }

        /// <summary>
        ///     True if fluxzy should capture raw packet matching exchanges
        /// </summary>
        [JsonInclude]
        public bool CaptureRawPacket { get; internal set; }

        /// <summary>
        /// </summary>
        [JsonInclude]
        public string? CaptureInterfaceName { get; internal set; }

        /// <summary>
        ///     Hosts that by pass proxy
        /// </summary>
        public IReadOnlyCollection<string> ByPassHost =>
            ByPassHostFlat.Split(new[] { ";", ",", "\r", "\n", "\t" }, StringSplitOptions.RemoveEmptyEntries)
                          .Distinct().ToList();

        [JsonInclude]
        public string ByPassHostFlat { get; internal set; } = "";

        /// <summary>
        ///     Archiving policy
        /// </summary>
        [JsonInclude]
        public ArchivingPolicy ArchivingPolicy { get; internal set; } = ArchivingPolicy.None;

        /// <summary>
        ///     Global alteration rules
        /// </summary>
#pragma warning disable CS0618 // Type or member is obsolete for JSON serialization
        public ReadOnlyCollection<Rule> AlterationRules => new(InternalAlterationRules);
#pragma warning restore CS0618 // Type or member is obsolete

        /// <summary>
        ///     Specify a filter which trigger save to directory when passed.
        ///     When this filter is null, all exchanges will be saved.
        /// </summary>
        [JsonInclude]
        public Filter? SaveFilter { get; internal set; }

        /// <summary>
        ///     Skip SSL decryption for any exchanges. This setting cannot be overriden by rules
        /// </summary>
        [JsonInclude]
        public bool GlobalSkipSslDecryption { get; internal set; }

        /// <summary>
        ///     When set to true, the raw network capture will be done out of process.
        /// </summary>
        [JsonInclude]
        public bool OutOfProcCapture { get; internal set; } = true;

        /// <summary>
        ///     Using bouncy castle for every ssl stream instead of OsDefault (SChannel or OpenSSL).
        ///     When false, bouncy castle is still used for the connections that a rule gives a
        ///     TLS fingerprint to.
        /// </summary>
        [JsonInclude]
        public bool UseBouncyCastle { get; internal set; }

        /// <summary>
        ///     Fluxzy will exit when the number of exchanges reaches this value.
        ///     Default value is null (no limit)
        /// </summary>
        [JsonInclude]
        public int? MaxExchangeCount { get; set; }

        /// <summary>
        ///     No proxy CONNECT parsing. The client will send directly requests as if fluxzy is a web server.
        /// </summary>
        [JsonInclude]
        public bool ReverseMode { get; internal set; }

        /// <summary>
        ///     When reverse mode forced port is set, fluxzy will use the specified port to connect to the remote instead of client
        ///     connected port
        /// </summary>
        [JsonInclude]
        public int? ReverseModeForcedPort { get; internal set; }

        /// <summary>
        ///     When set to true, fluxzy will expect plain http for reverse mode
        /// </summary>
        [JsonInclude]
        public bool ReverseModePlainHttp { get; internal set; }

        /// <summary>
        ///     The current proxy authentication setting if any
        /// </summary>
        [JsonInclude]
        public ProxyAuthentication? ProxyAuthentication { get; internal set; }

        /// <summary>
        ///     Use a provided configuration file instead of default
        ///     to determine user agent used in UserAgentAction
        /// </summary>
        [JsonInclude]
        public string? UserAgentActionConfigurationFile { get; internal set; }

        /// <summary>
        ///     Skip remote certificate validation, default false
        /// </summary>
        [JsonInclude]
        public bool SkipRemoteCertificateValidation { get; internal set; }

        /// <summary>
        ///    Indicates whether Fluxzy should use HTTP/2 for client connections when supported.
        /// </summary>
        [JsonInclude]
        public bool ServeH2 { get; internal set; }

        /// <summary>
        ///     When the connection target is an IP, read the host name from the client's TLS SNI and use
        ///     it for the certificate, the recorded authority and the upstream SNI, pinning the original
        ///     IP (no extra DNS). Falls back to the IP when no usable SNI is present. Default false.
        /// </summary>
        [JsonInclude]
        public bool RecoverHostNameFromSni { get; internal set; }

        /// <summary>
        ///     When set to true, the server certificate will be exported as PEM in the SSL connection information.
        ///     This is useful for diagnostics or auditing purposes.
        /// </summary>
        [JsonInclude]
        public bool ExportCertificateInSslInfo { get; internal set; }

        /// <summary>
        ///     When enabled, Fluxzy will attempt to identify the local process
        ///     that initiated each connection using the source port.
        ///     Only works for localhost connections. Default is false.
        /// </summary>
        [JsonInclude]
        public bool EnableProcessTracking { get; internal set; }

        /// <summary>
        ///     When enabled, the IsSelfFilter will also consider 10.0.2.2 as a local address.
        ///     This is useful when Fluxzy is used with Android emulators where 10.0.2.2
        ///     represents the host machine from within the emulator. Default is true.
        /// </summary>
        [JsonInclude]
        public bool IncludeAndroidEmulatorHost { get; internal set; } = true;

        /// <summary>
        ///     When enabled, Fluxzy will announce its presence on the local network via mDNS.
        ///     This allows clients to discover the proxy automatically. Default is false.
        /// </summary>
        [JsonInclude]
        public bool EnableDiscoveryService { get; internal set; }

        /// <summary>
        ///     Directories containing .proto files for gRPC/protobuf decoding in formatters.
        /// </summary>
        [JsonInclude]
        public List<string> ProtoDirectories { get; internal set; } = new();

        /// <summary>
        ///     When false (default), header values whose name matches <see cref="LogRedactedHeaders" />
        ///     are replaced with "&lt;redacted, len=N&gt;" in Trace-level envelope logs (event 1099).
        ///     Set to true only when you accept emitting credentials and cookies to your logging backend.
        /// </summary>
        [JsonInclude]
        public bool LogIncludeSensitiveHeaders { get; internal set; }

        /// <summary>
        ///     Case-insensitive set of header names whose values are redacted in Trace-level
        ///     envelope logs unless <see cref="LogIncludeSensitiveHeaders" /> is true.
        /// </summary>
        [JsonInclude]
        public HashSet<string> LogRedactedHeaders { get; internal set; } =
            new(StringComparer.OrdinalIgnoreCase) {
                "Authorization",
                "Proxy-Authorization",
                "Cookie",
                "Set-Cookie",
                "X-Auth-Token"
            };

        /// <summary>
        ///     When true, Fluxzy will not register its built-in rules
        ///     (welcome page on self-requests, CA download endpoint at /ca).
        /// </summary>
        [JsonInclude]
        public bool SkipInternalRules { get; internal set; }

        /// <summary>
        ///     When true, disables the built-in rule that pins the upstream connection on
        ///     exchanges carrying NTLM or Negotiate/Kerberos credentials. Pinning is on by
        ///     default because such connection-oriented auth otherwise breaks through the proxy.
        /// </summary>
        [JsonInclude]
        public bool DisableAutomaticConnectionAuthPinning { get; internal set; }

        /// <summary>
        ///     Maximum number of distinct authorities a single downstream connection may pin an
        ///     upstream connection for. Bounds the sockets a client can hold by sending
        ///     NTLM/Negotiate credentials to many hosts; extra authorities use the shared pool.
        /// </summary>
        [JsonInclude]
        public int MaxPinnedConnectionsPerDownstream { get; internal set; } = 64;

        /// <summary>
        ///     The database that names the clients behind a TLS fingerprint, read by
        ///     <see cref="Rules.Filters.TlsClientNameFilter" />. It can be changed while the proxy
        ///     runs: the next evaluation of the filter uses the new one.
        /// </summary>
        [JsonIgnore]
        public TlsClientDatabase TlsClientDatabase
        {
            get => _tlsClientDatabase;
            internal set => _tlsClientDatabase = value;
        }

        /// <summary>
        ///     What an exchange that presents the TLS and HTTP/2 fingerprints of its client to the
        ///     remote does with what the client offers and fluxzy cannot negotiate: leave it out, or
        ///     offer it and fail when the server builds on it. Default is
        ///     <see cref="Fluxzy.FingerprintMirrorPolicy.BestEffort" />.
        /// </summary>
        [JsonInclude]
        public FingerprintMirrorPolicy FingerprintMirrorPolicy { get; internal set; } =
            FingerprintMirrorPolicy.BestEffort;

        /// <summary>
        ///     When true, the TLS fingerprint of every client is collected, even when no rule
        ///     reads it, so that each exchange is archived with the JA4 of its client
        ///     (<see cref="IExchange.ClientJa4" />). When false, which is the default, the
        ///     fingerprint is only collected while a rule reads it.
        ///     The same goes for the HTTP/2 fingerprint (<see cref="IExchange.ClientH2Fingerprint" />)
        ///     of a client that speaks HTTP/2 to fluxzy, which this setting does not make it do.
        /// </summary>
        [JsonInclude]
        public bool CollectTlsClientFingerprint { get; internal set; }

        internal IEnumerable<Rule> FixedRules()
        {
            if (!DisableAutomaticConnectionAuthPinning) {
                yield return new Rule(
                    new PinUpstreamConnectionAction(),
                    new RequestHeaderFilter("^(NTLM|Negotiate|Kerberos)",
                        StringSelectorOperation.Regex, "Authorization"));
            }

            if (GlobalSkipSslDecryption) {
                yield return new Rule(new SkipSslTunnelingAction(), AnyFilter.Default);
            }

            if (SkipInternalRules) {
                yield break;
            }

            yield return new Rule(
                new MountCertificateAuthorityAction(), new FilterCollection(new IsSelfFilter(),
                    new PathFilter("/ca", StringSelectorOperation.StartsWith)) {
                    Operation = SelectorCollectionOperation.And
                });

            yield return new Rule(
                new MountWelcomePageAction(), new IsSelfFilter());
        }

        /// <summary>
        ///     Create a default setting for a fluxzy capture session.
        ///     Fluxzy will listen on 127.0.0.1 on port 44344
        /// </summary>
        /// <returns></returns>
        public static FluxzySetting CreateDefault()
        {
            return new FluxzySetting {
                ConnectionPerHost = FluxzySharedSetting.MaxConnectionPerHost
            }.SetBoundAddress(IPAddress.Loopback, 44344);
        }

        /// <summary>
        ///     Create a default setting for a fluxzy capture session with provided address and port
        /// </summary>
        /// <param name="address"></param>
        /// <param name="port"></param>
        /// <returns></returns>
        public static FluxzySetting CreateDefault(IPAddress address, int port)
        {
            return new FluxzySetting {
                ConnectionPerHost = FluxzySharedSetting.MaxConnectionPerHost
            }.SetBoundAddress(address, port);
        }

        /// <summary>
        ///     Create a default instance and listen on IPv4 loopback address
        /// </summary>
        /// <param name="port"></param>
        /// <returns></returns>
        public static FluxzySetting CreateLocal(int port = 44344)
        {
            return CreateDefault(IPAddress.Loopback, port);
        }

        /// <summary>
        ///     Creates a FluxzySetting with a randomly generated local port number and bound to the IPv4 loopback address.
        /// </summary>
        /// <returns>A FluxzySetting object with the local port number set to a random value.</returns>
        public static FluxzySetting CreateLocalRandomPort()
        {
            return CreateLocal(0);
        }
    }
}
