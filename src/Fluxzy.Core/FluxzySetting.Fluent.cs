// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Authentication;
using Fluxzy.Certificates;
using Fluxzy.Core.ClientHello;
using Fluxzy.Rules;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Extensions;
using Fluxzy.Rules.Filters;
using Fluxzy.Rules.Filters.RequestFilters;
using Action = Fluxzy.Rules.Action;

#pragma warning disable CS0618 // Type or member is obsolete

namespace Fluxzy
{
    public partial class FluxzySetting
    {
        public FluxzySetting SetSaveFilter(Filter saveFilter)
        {
            SaveFilter = saveFilter;

            return this;
        }

        public FluxzySetting ClearSaveFilter()
        {
            SaveFilter = null;

            return this;
        }

        /// <summary>
        ///     Set hosts that bypass the proxy
        /// </summary>
        /// <param name="hosts"></param>
        /// <returns></returns>
        public FluxzySetting SetByPassedHosts(params string[] hosts)
        {
            ByPassHostFlat = string.Join(";", hosts.Distinct());

            return this;
        }

        /// <summary>
        ///     Set archiving policy
        /// </summary>
        /// <param name="archivingPolicy"></param>
        /// <returns></returns>
        /// <exception cref="ArgumentNullException"></exception>
        public FluxzySetting SetArchivingPolicy(ArchivingPolicy archivingPolicy)
        {
            ArchivingPolicy = archivingPolicy ?? throw new ArgumentNullException(nameof(archivingPolicy));

            return this;
        }

        public FluxzySetting SetOutDirectory(string directoryName)
        {
            ArchivingPolicy = ArchivingPolicy.CreateFromDirectory(directoryName);

            return this;
        }

        /// <summary>
        ///     Avoid certificate validation
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public FluxzySetting SetSkipRemoteCertificateValidation(bool value)
        {
            SkipRemoteCertificateValidation = value;

            return this;
        }

        /// <summary>
        ///     Disables the built-in rule that pins the upstream connection on exchanges carrying
        ///     NTLM or Negotiate/Kerberos credentials. Pinning is on by default; disabling it makes
        ///     connection-oriented authentication break through the proxy.
        /// </summary>
        public FluxzySetting SetDisableAutomaticConnectionAuthPinning(bool value)
        {
            DisableAutomaticConnectionAuthPinning = value;

            return this;
        }

        /// <summary>
        ///     Sets the maximum number of distinct authorities a single downstream connection may
        ///     pin an upstream connection for (connection-oriented auth). Bounds the sockets a
        ///     client can hold; extra authorities fall back to the shared pool.
        /// </summary>
        public FluxzySetting SetMaxPinnedConnectionsPerDownstream(int value)
        {
            MaxPinnedConnectionsPerDownstream = value;

            return this;
        }

        /// <summary>
        ///     Add hosts that fluxzy should not decrypt
        /// </summary>
        /// <param name="hosts"></param>
        /// <returns></returns>
        public FluxzySetting AddTunneledHosts(params string[] hosts)
        {
            foreach (var host in hosts.Where(h => !string.IsNullOrWhiteSpace(h))) {
                InternalAlterationRules.Add(new Rule(
                    new SkipSslTunnelingAction(),
                    new HostFilter(host, StringSelectorOperation.Exact)));
            }

            return this;
        }

        /// <summary>
        ///     Clear all bound addresses
        /// </summary>
        /// <returns></returns>
        public FluxzySetting ClearBoundAddresses()
        {
            BoundPoints.Clear();

            return this;
        }

        /// <summary>
        ///     Append a new endpoint to the bound address list
        /// </summary>
        /// <param name="endpoint">The IP address and port to listen to</param>
        /// <param name="default">
        ///     If this Endpoint is the default endpoint. When true, the automatic system proxy address will
        ///     prioritize this endpoint
        /// </param>
        /// <returns></returns>
        public FluxzySetting AddBoundAddress(IPEndPoint endpoint, bool? @default = null)
        {
            var isDefault = @default ?? BoundPoints.All(e => !e.Default);
            BoundPoints.Add(new ProxyBindPoint(endpoint, isDefault));

            return this;
        }

        /// <summary>
        ///     Append a new endpoint to the bound address list
        /// </summary>
        /// <param name="boundAddress">Valid IPv4 or IPv6 address to listen to</param>
        /// <param name="port">Port number to listen to</param>
        /// <param name="default">
        ///     If this Endpoint is the default endpoint. When true, the automatic system proxy address will
        ///     prioritize this endpoint
        /// </param>
        /// <returns></returns>
        /// <exception cref="ArgumentException"></exception>
        /// <exception cref="ArgumentOutOfRangeException"></exception>
        public FluxzySetting AddBoundAddress(string boundAddress, int port, bool? @default = null)
        {
            if (!IPAddress.TryParse(boundAddress, out var address)) {
                throw new ArgumentException($"{boundAddress} is not a valid IP address");
            }

            if (port < 0 || port >= ushort.MaxValue) {
                throw new ArgumentOutOfRangeException(nameof(port), $"port should be between 1 and {ushort.MaxValue}");
            }

            return AddBoundAddress(new IPEndPoint(address, port), @default);
        }

        /// <summary>
        ///     Append a new endpoint to the bound address list
        /// </summary>
        /// <param name="boundAddress">Valid IPv4 or IPv6 address to listen to. This property accepts IpAddress.Any (0.0.0.0).</param>
        /// <param name="port">Port number to listen to</param>
        /// <param name="default">
        ///     If this Endpoint is the default endpoint. When true, the automatic system proxy address will
        ///     prioritize this endpoint
        /// </param>
        /// <returns></returns>
        /// <exception cref="ArgumentOutOfRangeException"></exception>
        public FluxzySetting AddBoundAddress(IPAddress boundAddress, int port, bool? @default = null)
        {
            if (port < 0 || port >= ushort.MaxValue) {
                throw new ArgumentOutOfRangeException(nameof(port), $"port should be between 1 and {ushort.MaxValue}");
            }

            return AddBoundAddress(new IPEndPoint(boundAddress, port), @default);
        }

        /// <summary>
        ///     Clear all bound addresses and set a new one
        /// </summary>
        /// <param name="boundAddress"></param>
        /// <param name="port"></param>
        /// <returns></returns>
        /// <exception cref="ArgumentException"></exception>
        /// <exception cref="ArgumentOutOfRangeException"></exception>
        public FluxzySetting SetBoundAddress(string boundAddress, int port)
        {
            if (!IPAddress.TryParse(boundAddress, out var address)) {
                throw new ArgumentException($"{boundAddress} is not a valid IP address");
            }

            if (port < 0 || port >= ushort.MaxValue) {
                throw new ArgumentOutOfRangeException(nameof(port), $"port should be between 1 and {ushort.MaxValue}");
            }

            BoundPoints.Clear();
            BoundPoints.Add(new ProxyBindPoint(new IPEndPoint(address, port), true));

            return this;
        }

        /// <summary>
        ///     Clear all bound addresses and set a new one
        /// </summary>
        /// <param name="boundAddress">Valid IPv4 or IPv6 address to listen to. This property accepts IpAddress.Any (0.0.0.0).</param>
        /// <param name="port">Port number to listen to</param>
        /// <returns></returns>
        /// <exception cref="ArgumentOutOfRangeException"></exception>
        public FluxzySetting SetBoundAddress(IPAddress boundAddress, int port)
        {
            if (port < 0 || port >= ushort.MaxValue) {
                throw new ArgumentOutOfRangeException(nameof(port), $"port should be between 1 and {ushort.MaxValue}");
            }

            BoundPoints.Clear();
            BoundPoints.Add(new ProxyBindPoint(new IPEndPoint(boundAddress, port), true));

            return this;
        }

        /// <summary>
        ///     Set the number of concurrent connection per host maintained by the connection pool excluding websocket connections.
        ///     This option is ignored for H2 remote connection
        /// </summary>
        /// <param name="connectionPerHost"></param>
        /// <returns></returns>
        /// <exception cref="ArgumentOutOfRangeException"></exception>
        public FluxzySetting SetConnectionPerHost(int connectionPerHost)
        {
            if (connectionPerHost < 1 || connectionPerHost > 1024) {
                throw new ArgumentOutOfRangeException(nameof(connectionPerHost), "value should be between 1 and 1024");
            }

            ConnectionPerHost = connectionPerHost;

            return this;
        }

        /// <summary>
        ///     Configure how long the proxy waits for an upstream `100 Continue`
        ///     before forwarding the request body anyway when the client used
        ///     `Expect: 100-continue`. A value of <see cref="TimeSpan.Zero"/> or
        ///     negative disables the interim-relay wait and makes the proxy send
        ///     the body immediately after the request headers.
        /// </summary>
        public FluxzySetting SetExpectContinueTimeout(TimeSpan timeout)
        {
            ExpectContinueTimeout = timeout;
            return this;
        }

        /// <summary>
        ///     Configure how long the proxy waits for an upstream connection to be fully
        ///     established (TCP connect, optional upstream proxy CONNECT and TLS handshake).
        ///     When the delay expires, the attempt is aborted and the client receives a 528
        ///     carrying the network error code `connection_timeout`. A value of
        ///     <see cref="TimeSpan.Zero"/>, negative or
        ///     <see cref="System.Threading.Timeout.InfiniteTimeSpan"/> disables the timeout.
        /// </summary>
        public FluxzySetting SetConnectionTimeout(TimeSpan timeout)
        {
            ConnectionTimeout = timeout;
            return this;
        }

        /// <summary>
        ///     Configure how long the proxy waits for the upstream response header once the
        ///     request has been fully sent. When the delay expires, the upstream connection
        ///     is aborted and the client receives a 528 carrying the network error code
        ///     `response_header_timeout`. A value of <see cref="TimeSpan.Zero"/>, negative or
        ///     <see cref="System.Threading.Timeout.InfiniteTimeSpan"/> disables the timeout.
        /// </summary>
        public FluxzySetting SetResponseHeaderTimeout(TimeSpan timeout)
        {
            ResponseHeaderTimeout = timeout;
            return this;
        }

        /// <summary>
        ///     Configure the maximum time the proxy waits between two successive response
        ///     body reads from the upstream before aborting the exchange (HTTP/1.1: the
        ///     connection is closed, HTTP/2: the stream is reset). Off by default; a value
        ///     of <see cref="TimeSpan.Zero"/>, negative or
        ///     <see cref="System.Threading.Timeout.InfiniteTimeSpan"/> disables it. Leave
        ///     disabled when proxying streams that can legitimately stay quiet for long
        ///     periods (server-sent events, long polling).
        /// </summary>
        public FluxzySetting SetResponseBodyIdleTimeout(TimeSpan timeout)
        {
            ResponseBodyIdleTimeout = timeout;
            return this;
        }

        /// <summary>
        ///     Set the default protocols used by fluxzy
        /// </summary>
        /// <param name="protocols"></param>
        /// <returns></returns>
        public FluxzySetting SetServerProtocols(SslProtocols protocols)
        {
            ServerProtocols = protocols;

            return this;
        }

        /// <summary>
        ///     If false, fluxzy will not check the revocation status of remote certificates.
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public FluxzySetting SetCheckCertificateRevocation(bool value)
        {
            CheckCertificateRevocation = value;

            return this;
        }

        /// <summary>
        ///     If true, fluxzy will automatically install the certificate in the user store.
        ///     This call needs administrator/root privileges.
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public FluxzySetting SetAutoInstallCertificate(bool value)
        {
            AutoInstallCertificate = value;

            return this;
        }

        /// <summary>
        ///     Skip global ssl decryption. Fluxzy will performs only blind ssl tunneling.
        ///     This option may disables several filters and actions based on clear text traffic.
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public FluxzySetting SetSkipGlobalSslDecryption(bool value)
        {
            GlobalSkipSslDecryption = value;

            return this;
        }

        /// <summary>
        ///     If true, Fluxzy will not register its built-in rules
        ///     (welcome page on self-requests, CA download endpoint at /ca).
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public FluxzySetting SetSkipInternalRules(bool value)
        {
            SkipInternalRules = value;

            return this;
        }

        /// <summary>
        ///     Change the default certificate used by fluxzy
        /// </summary>
        /// <returns></returns>
        public FluxzySetting SetCaCertificate(Certificate caCertificate)
        {
            CaCertificate = caCertificate;

            return this;
        }

        public FluxzySetting SetDisableCertificateCache(bool value)
        {
            DisableCertificateCache = value;

            return this;
        }

        /// <summary>
        ///     Remove existing alteration rules
        /// </summary>
        /// <returns></returns>
        public FluxzySetting ClearAlterationRules()
        {
            InternalAlterationRules.Clear();

            return this;
        }

        /// <summary>
        ///     Add alteration rules
        /// </summary>
        /// <param name="rules"></param>
        /// <returns></returns>
        public FluxzySetting AddAlterationRules(params Rule[] rules)
        {
            InternalAlterationRules.AddRange(rules);

            return this;
        }

        /// <summary>
        ///     Add alteration rules
        /// </summary>
        /// <param name="rules"></param>
        /// <returns></returns>
        public FluxzySetting AddAlterationRules(IEnumerable<Rule> rules)
        {
            InternalAlterationRules.AddRange(rules);

            return this;
        }

        /// <summary>
        ///     Add alteration rules from a filter and an action
        /// </summary>
        /// <param name="action"></param>
        /// <param name="filter"></param>
        /// <returns></returns>
        public FluxzySetting AddAlterationRules(Action action, Filter filter)
        {
            InternalAlterationRules.Add(new Rule(action, filter));

            return this;
        }

        /// <summary>
        ///     Add alteration rules for any requests
        /// </summary>
        /// <param name="action"></param>
        /// <returns></returns>
        public FluxzySetting AddAlterationRulesForAny(Action action)
        {
            InternalAlterationRules.Add(new Rule(action, AnyFilter.Default));

            return this;
        }

        /// <summary>
        ///     Add alteration rules from a config file
        /// </summary>
        /// <param name="plainConfiguration"></param>
        /// <returns></returns>
        public FluxzySetting AddAlterationRules(string plainConfiguration)
        {
            var parser = new RuleConfigParser();

            var ruleSet = parser.TryGetRuleSetFromYaml(plainConfiguration, out var readErrors);

            if (readErrors != null && readErrors.Any()) {
                throw new ArgumentException($"Invalid configuration:\r\n {string.Join("\r\n", readErrors)}");
            }

            AddAlterationRules(ruleSet!.Rules.SelectMany(s => s.GetAllRules()));

            return this;
        }

        /// <summary>
        ///     If true, fluxzy will act directly as the web server.
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public FluxzySetting SetReverseMode(bool value)
        {
            ReverseMode = value;

            return this;
        }

        /// <summary>
        ///     Set Reverse mode forced port
        /// </summary>
        /// <param name="port"></param>
        /// <returns></returns>
        public FluxzySetting SetReverseModeForcedPort(int port)
        {
            ReverseModeForcedPort = port;

            return this;
        }

        /// <summary>
        ///     When true, fluxzy will expect plain HTTP directly from the client.
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public FluxzySetting SetReverseModePlainHttp(bool value)
        {
            if (value) {
                ReverseMode = true;
            }

            ReverseModePlainHttp = value;

            return this;
        }

        /// <summary>
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public FluxzySetting SetVerbose(bool value)
        {
            Verbose = value;

            return this;
        }

        /// <summary>
        ///     Use the managed BouncyCastle engine for every upstream connection
        /// </summary>
        /// <returns></returns>
        public FluxzySetting UseBouncyCastleSslEngine()
        {
            UseBouncyCastle = true;

            return this;
        }

        /// <summary>
        ///     Use the default SSL Engine provided by the operating system. A connection that
        ///     a rule gives a TLS fingerprint to still goes through the BouncyCastle engine,
        ///     the only one that can shape its ClientHello.
        /// </summary>
        /// <returns></returns>
        public FluxzySetting UseOsSslEngine()
        {
            UseBouncyCastle = false;

            return this;
        }

        /// <summary>
        ///     Set the directory of the certificate cache.
        /// </summary>
        /// <param name="path"></param>
        /// <returns></returns>
        public FluxzySetting SetCertificateCacheDirectory(string path)
        {
            CertificateCacheDirectory = path;

            return this;
        }

        /// <summary>
        ///     Set up a new rule adding chain
        /// </summary>
        /// <returns></returns>
        public IConfigureFilterBuilder ConfigureRule()
        {
            var addFilter = new ConfigureFilterBuilderBuilder(this);

            return addFilter;
        }

        /// <summary>
        /// </summary>
        /// <param name="proxyAuthentication"></param>
        /// <returns></returns>
        public FluxzySetting SetProxyAuthentication(ProxyAuthentication proxyAuthentication)
        {
            ProxyAuthentication = proxyAuthentication;

            return this;
        }

        /// <summary>
        /// </summary>
        /// <param name="configurationFile"></param>
        /// <returns></returns>
        public FluxzySetting SetUserAgentActionConfigurationFile(string configurationFile)
        {
            UserAgentActionConfigurationFile = configurationFile;

            return this;
        }

        /// <summary>
        ///    Set whether to serve H2 to clients
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public FluxzySetting SetServeH2(bool value)
        {
            ServeH2 = value;
            return this;
        }

        /// <summary>
        ///     Enable reading the host name from the TLS SNI when the connect target is an IP (the IP is
        ///     pinned for the upstream connection). Default false.
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public FluxzySetting SetRecoverHostNameFromSni(bool value)
        {
            RecoverHostNameFromSni = value;
            return this;
        }

        /// <summary>
        ///     When set to true, the server certificate will be exported as PEM in the SSL connection information.
        ///     This is useful for diagnostics or auditing purposes.
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public FluxzySetting SetExportCertificateInSslInfo(bool value)
        {
            ExportCertificateInSslInfo = value;
            return this;
        }

        /// <summary>
        ///     Set the database that names the clients behind a TLS fingerprint. To complete the
        ///     one shipped with fluxzy, pass <c>TlsClientDatabase.BuiltIn.With(...)</c>. Can be
        ///     called while the proxy runs.
        /// </summary>
        public FluxzySetting SetTlsClientDatabase(TlsClientDatabase database)
        {
            TlsClientDatabase = database ?? throw new ArgumentNullException(nameof(database));

            return this;
        }

        /// <summary>
        ///     Collect the TLS fingerprint of every client, even when no rule reads it, so that
        ///     each exchange is archived with the JA4 of its client. Off by default: the
        ///     fingerprint is then only collected while a rule reads it.
        ///     The HTTP/2 fingerprint of a client that speaks HTTP/2 to fluxzy is archived as well.
        /// </summary>
        public FluxzySetting SetCollectTlsClientFingerprint(bool value)
        {
            CollectTlsClientFingerprint = value;

            return this;
        }

        /// <summary>
        ///     Set what an exchange that presents the TLS and HTTP/2 fingerprints of its client to
        ///     the remote (<c>MirrorClientFingerprintAction</c>) does with what the client offers and fluxzy
        ///     cannot negotiate: leave it out, or offer it and answer with a 528 when the handshake
        ///     fails because of it.
        /// </summary>
        public FluxzySetting SetFingerprintMirrorPolicy(FingerprintMirrorPolicy policy)
        {
            FingerprintMirrorPolicy = policy;

            return this;
        }

        /// <summary>
        ///     Enable or disable process tracking for localhost connections.
        ///     When enabled, Fluxzy will attempt to identify the local process
        ///     that initiated each connection using the source port.
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public FluxzySetting SetEnableProcessTracking(bool value)
        {
            EnableProcessTracking = value;
            return this;
        }

        /// <summary>
        ///     Enable or disable inclusion of Android emulator host (10.0.2.2) in IsSelfFilter.
        ///     When enabled, the IsSelfFilter will also consider 10.0.2.2 as a local address.
        ///     This is useful when Fluxzy is used with Android emulators where 10.0.2.2
        ///     represents the host machine from within the emulator. Default is true.
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public FluxzySetting SetIncludeAndroidEmulatorHost(bool value)
        {
            IncludeAndroidEmulatorHost = value;
            return this;
        }

        /// <summary>
        ///     Add a directory containing .proto files for gRPC/protobuf decoding.
        /// </summary>
        /// <param name="directory"></param>
        /// <returns></returns>
        public FluxzySetting AddProtoDirectory(string directory)
        {
            ProtoDirectories.Add(directory);
            return this;
        }

        /// <summary>
        ///     Enable or disable the mDNS discovery service.
        ///     When enabled, Fluxzy will announce its presence on the local network,
        ///     allowing clients to discover the proxy automatically.
        /// </summary>
        /// <param name="value"></param>
        /// <returns></returns>
        public FluxzySetting SetEnableDiscoveryService(bool value)
        {
            EnableDiscoveryService = value;
            return this;
        }
    }
}
