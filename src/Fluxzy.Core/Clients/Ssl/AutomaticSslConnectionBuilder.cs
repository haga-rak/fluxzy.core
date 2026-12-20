// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Clients.Ssl.BouncyCastle;
using Fluxzy.Clients.Ssl.SChannel;

namespace Fluxzy.Clients.Ssl
{
    /// <summary>
    ///     Chooses the TLS engine for each upstream connection. The engine of the operating
    ///     system cannot shape its ClientHello, so a connection that asks for a TLS fingerprint
    ///     goes to BouncyCastle. Every other connection stays on the engine of the operating
    ///     system.
    /// </summary>
    internal sealed class AutomaticSslConnectionBuilder : ISslConnectionBuilder
    {
        private readonly ISslConnectionBuilder _fingerprintEngine;
        private readonly ISslConnectionBuilder _defaultEngine;

        public AutomaticSslConnectionBuilder(
            ISslConnectionBuilder defaultEngine, ISslConnectionBuilder fingerprintEngine)
        {
            _defaultEngine = defaultEngine;
            _fingerprintEngine = fingerprintEngine;
        }

        /// <summary>
        ///     The builder for a proxy or a handler: BouncyCastle for every connection when it
        ///     was asked for, otherwise an engine chosen per connection.
        /// </summary>
        public static ISslConnectionBuilder Create(bool alwaysUseBouncyCastle)
        {
            if (alwaysUseBouncyCastle)
                return new BouncyCastleConnectionBuilder();

            return new AutomaticSslConnectionBuilder(
                new SChannelConnectionBuilder(), new BouncyCastleConnectionBuilder());
        }

        public Task<SslConnection> AuthenticateAsClient(
            Stream innerStream, SslConnectionBuilderOptions sslOptions, Action<string> onKeyReceived,
            CancellationToken token)
        {
            var engine = RequiresFingerprintEngine(sslOptions) ? _fingerprintEngine : _defaultEngine;

            return engine.AuthenticateAsClient(innerStream, sslOptions, onKeyReceived, token);
        }

        internal static bool RequiresFingerprintEngine(SslConnectionBuilderOptions sslOptions)
        {
            var settings = sslOptions.AdvancedTlsSettings;

            return settings?.TlsFingerPrint != null
                   || settings?.ClientHelloMirror is { IsAvailable: true };
        }
    }
}
