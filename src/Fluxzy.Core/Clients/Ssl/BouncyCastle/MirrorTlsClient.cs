// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Text;
using Fluxzy.Clients.Ssl.Mirror;
using Fluxzy.Core.ClientHello;
using Org.BouncyCastle.Tls;

#pragma warning disable SYSLIB0039

namespace Fluxzy.Clients.Ssl.BouncyCastle
{
    /// <summary>
    ///     A TLS client that offers what a <see cref="ClientHelloMirror" /> holds, instead of
    ///     the defaults of the engine. The order of the extensions on the wire is not decided
    ///     here but in <see cref="FluxzyClientProtocol" />, which writes the ClientHello.
    /// </summary>
    internal sealed class MirrorTlsClient : DefaultTlsClient
    {
        private const ushort Tls12 = 0x0303;

        private readonly FluxzyCrypto _crypto;
        private readonly ClientHelloMirror _mirror;
        private readonly ClientHelloMirrorSession _session;
        private readonly TlsAuthentication _tlsAuthentication;

        private readonly ProtocolVersion[] _protocolVersions;
        private readonly IList<ProtocolName>? _protocolNames;
        private readonly IList<ServerName>? _serverNames;
        private readonly int[] _supportedGroups;
        private readonly int[] _keyShareGroups;
        private readonly IList<SignatureAndHashAlgorithm> _signatureAlgorithms;

        public MirrorTlsClient(
            ClientHelloMirrorSession session,
            SslConnectionBuilderOptions builderOptions,
            TlsAuthentication tlsAuthentication,
            FluxzyCrypto crypto)
            : base(crypto)
        {
            _session = session;
            _mirror = session.Mirror;
            _tlsAuthentication = tlsAuthentication;
            _crypto = crypto;

            _protocolVersions = GetProtocolVersions(_mirror, builderOptions.EnabledSslProtocols);
            _protocolNames = GetProtocolNames(_mirror, builderOptions.ApplicationProtocols);
            _serverNames = GetServerNames(builderOptions.TargetHost);
            _supportedGroups = ToEngineGroups(_mirror.SupportedGroups);
            _keyShareGroups = ToEngineGroups(_mirror.KeyShareGroups);
            _signatureAlgorithms = ToEngineSignatureAlgorithms(_mirror.SignatureAlgorithms);
        }

        public override void Init(TlsClientContext context)
        {
            base.Init(context);

            _crypto.UpdateContext(context);

            m_cipherSuites = _session.CipherSuites;
            m_protocolVersions = _protocolVersions;
        }

        public override IDictionary<int, byte[]> GetClientExtensions()
        {
            // The engine first writes its own view, which also sets what it will accept from
            // the server (groups, signature algorithms).
            var extensions = base.GetClientExtensions();

            _session.Apply(extensions);

            return extensions;
        }

        public override IList<int> GetEarlyKeyShareGroups()
        {
            return _keyShareGroups;
        }

        protected override IList<int> GetSupportedGroups(IList<int> namedGroupRoles)
        {
            return _supportedGroups;
        }

        protected override IList<SignatureAndHashAlgorithm> GetSupportedSignatureAlgorithms()
        {
            return _signatureAlgorithms;
        }

        protected override IList<ServerName>? GetSniServerNames()
        {
            return _serverNames;
        }

        protected override IList<ProtocolName>? GetProtocolNames()
        {
            return _protocolNames;
        }

        protected override CertificateStatusRequest? GetCertificateStatusRequest()
        {
            // status_request is replayed from the client, when it sent one.
            return null;
        }

        public override bool ShouldUseExtendedMasterSecret()
        {
            return _mirror.HasExtension(TlsExtensionTypes.ExtendedMasterSecret);
        }

        public override void NotifySecureRenegotiation(bool secureRenegotiation)
        {
            // The engine refuses a server without secure renegotiation. A client that asks for
            // it neither by extension nor by cipher suite accepts such a server: so does its mirror.
            if (!secureRenegotiation && !AsksForSecureRenegotiation())
                return;

            base.NotifySecureRenegotiation(secureRenegotiation);
        }

        public override TlsAuthentication GetAuthentication()
        {
            return _tlsAuthentication;
        }

        private bool AsksForSecureRenegotiation()
        {
            return _mirror.HasExtension(TlsExtensionTypes.RenegotiationInfo)
                   || Array.IndexOf(_mirror.CipherSuites, (ushort) CipherSuite.TLS_EMPTY_RENEGOTIATION_INFO_SCSV) >= 0;
        }

        /// <summary>
        ///     The versions of the client, without those a rule on the exchange excluded
        ///     (<c>ForceTlsVersionAction</c>).
        /// </summary>
        private static ProtocolVersion[] GetProtocolVersions(ClientHelloMirror mirror, SslProtocols allowed)
        {
            var result = new List<ProtocolVersion>(mirror.EngineVersions.Length);

            foreach (var version in mirror.EngineVersions) {
                if (version == TlsExtensionTypes.NormalizedGrease) {
                    result.Add(ProtocolVersion.Grease);

                    continue;
                }

                if (allowed == SslProtocols.None || allowed.HasFlag(ToSslProtocols(version)))
                    result.Add(ProtocolVersion.Get(version >> 8, version & 0xFF));
            }

            if (result.Exists(v => !ReferenceEquals(v, ProtocolVersion.Grease)))
                return result.ToArray();

            // The rule excludes every version of the client: the rule decides.
            return ProtocolVersionHelper.GetProtocolVersions(null, false, allowed)
                   ?? ProtocolVersion.TLSv13.DownTo(ProtocolVersion.TLSv12);
        }

        private static SslProtocols ToSslProtocols(ushort version)
        {
            return version switch {
                0x0301 => SslProtocols.Tls,
                0x0302 => SslProtocols.Tls11,
                Tls12 => SslProtocols.Tls12,
                _ => SslProtocols.Tls13
            };
        }

        /// <summary>
        ///     The protocols of the client that this connection may speak, in the order of the
        ///     client. Null, hence no ALPN, for a client that sent none.
        /// </summary>
        private static IList<ProtocolName>? GetProtocolNames(
            ClientHelloMirror mirror, IReadOnlyCollection<SslApplicationProtocol> allowed)
        {
            if (!mirror.HasExtension(TlsExtensionTypes.ApplicationLayerProtocolNegotiation))
                return null;

            var result = new List<ProtocolName>(2);

            foreach (var name in mirror.AlpnProtocols) {
                foreach (var protocol in allowed) {
                    if (Encoding.Latin1.GetString(protocol.Protocol.Span) == name)
                        result.Add(ProtocolName.AsRawBytes(Encoding.Latin1.GetBytes(name)));
                }
            }

            if (result.Count > 0)
                return result;

            // The client only speaks protocols this connection cannot carry.
            foreach (var protocol in allowed) {
                result.Add(ProtocolName.AsRawBytes(protocol.Protocol.ToArray()));
            }

            return result.Count == 0 ? null : result;
        }

        private static IList<ServerName>? GetServerNames(string targetHost)
        {
            // As any client: no server name for an address.
            if (IPAddress.TryParse(targetHost, out _))
                return null;

            return new List<ServerName> { new(0, Encoding.UTF8.GetBytes(targetHost)) };
        }

        private static int[] ToEngineGroups(ushort[] groups)
        {
            var result = new int[groups.Length];

            for (var i = 0; i < groups.Length; i++) {
                // The engine knows a single GREASE group.
                result[i] = groups[i] == TlsExtensionTypes.NormalizedGrease ? NamedGroup.grease : groups[i];
            }

            return result;
        }

        private static IList<SignatureAndHashAlgorithm> ToEngineSignatureAlgorithms(ushort[] signatureAlgorithms)
        {
            var result = new List<SignatureAndHashAlgorithm>(signatureAlgorithms.Length);

            foreach (var signatureAlgorithm in signatureAlgorithms) {
                var hash = SignatureScheme.GetHashAlgorithm(signatureAlgorithm);
                var signature = SignatureScheme.GetSignatureAlgorithm(signatureAlgorithm);

                try {
                    result.Add(SignatureAndHashAlgorithm.GetInstance(hash, signature));
                }
                catch (ArgumentException) {
                    // A value the engine has no name for, offered by an exact mirror.
                    result.Add(new SignatureAndHashAlgorithm(hash, signature));
                }
            }

            return result;
        }
    }
}
