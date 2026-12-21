// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Core.ClientHello;
using Fluxzy.Logging;
using Fluxzy.Misc.Streams;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fluxzy.Core
{
    internal class SecureConnectionUpdater
    {
        private static readonly List<SslApplicationProtocol> H11Protocols = new List<SslApplicationProtocol> { SslApplicationProtocol.Http11 };
        private static readonly List<SslApplicationProtocol> H11AndH2Protocols = new List<SslApplicationProtocol> { SslApplicationProtocol.Http2, SslApplicationProtocol.Http11 };
        

        private readonly ICertificateProvider _certificateProvider;
        private readonly bool _serveH2;
        private readonly ClientH2FingerprintCollector _clientH2FingerprintCollector;
        private readonly ILogger _logger;

        /// <param name="certificateProvider"></param>
        /// <param name="serveH2">Whether HTTP/2 is offered to every client</param>
        /// <param name="logger"></param>
        /// <param name="clientH2FingerprintCollector">
        ///     While a rule reads the HTTP/2 fingerprint of the clients, HTTP/2 is offered to
        ///     them even without <paramref name="serveH2" />: a fingerprint can only be read
        ///     from a client that speaks HTTP/2.
        /// </param>
        public SecureConnectionUpdater(
            ICertificateProvider certificateProvider, bool serveH2, ILogger? logger = null,
            ClientH2FingerprintCollector? clientH2FingerprintCollector = null)
        {
            _certificateProvider = certificateProvider;
            _serveH2 = serveH2;
            _clientH2FingerprintCollector = clientH2FingerprintCollector ?? ClientH2FingerprintCollector.Disabled;
            _logger = logger ?? NullLogger.Instance;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool DetectTlsClientHello(ReadOnlySpan<byte> data)
        {
            return data[0] == 0x16;
        }

        /// <param name="stream">The connection with the client.</param>
        /// <param name="host">The host to impersonate.</param>
        /// <param name="context"></param>
        /// <param name="token"></param>
        /// <param name="clientHello">
        ///     The first bytes of the client when they were already read. Its stream then replaces
        ///     <paramref name="stream" />. A result without data is ignored.
        /// </param>
        public async Task<SecureConnectionUpdateResult> AuthenticateAsServer(
            Stream stream, string host, ExchangeContext context, CancellationToken token,
            ClientHelloReadResult? clientHello = null)
        {
            Stream handshakeStream;

            if (clientHello is { HasData: true }) {
                if (!clientHello.IsTlsHandshake) {
                    // This is a regular CONNECT request without SSL
                    return new SecureConnectionUpdateResult(false, clientHello.Stream, clientHello.Stream);
                }

                handshakeStream = clientHello.Stream;
            }
            else {
                var buffer = new byte[1];

                if (stream is NetworkStream networkStream && networkStream.DataAvailable) {
                    networkStream.ReadExact(buffer);
                }
                else {
                    await stream.ReadExactAsync(buffer, token).ConfigureAwait(false);
                }

                if (!DetectTlsClientHello(buffer)) {
                    // This is a regular CONNECT request without SSL
                    return new SecureConnectionUpdateResult(false, new CombinedReadonlyStream(false, buffer, stream), stream);
                }

                handshakeStream = new RecomposedStream(new CombinedReadonlyStream(false, buffer, stream), stream);
            }

            var secureStream = new SslStream(handshakeStream, false);

            X509Certificate2 certificate;

            try {
                certificate = context.ServerCertificate ?? _certificateProvider.GetCertificate(host);
            }
            catch (Exception e) {
                FluxzyLogEvents.CertificateResolutionFailed(_logger, e, host);
                throw;
            }

            try {

                var effectiveServeH2 = (_serveH2 || _clientH2FingerprintCollector.OffersH2)
                                       && !context.ForceServeHttp11;

                var sslProtocols = SslProtocols.None;

                if (effectiveServeH2) {
                    sslProtocols = SslProtocols.Tls12;

#if NET8_0_OR_GREATER
                    sslProtocols |= SslProtocols.Tls13;
#endif
                }

                var sslServerAuthenticationOptions = new SslServerAuthenticationOptions
                {
                    ApplicationProtocols = effectiveServeH2 ? H11AndH2Protocols : H11Protocols,
                    EnabledSslProtocols = sslProtocols,
                    ClientCertificateRequired = false,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                    EncryptionPolicy = EncryptionPolicy.RequireEncryption,
                    ServerCertificateSelectionCallback = (sender, name) => certificate
                };

                await secureStream
                    .AuthenticateAsServerAsync(sslServerAuthenticationOptions, token)
                    .ConfigureAwait(false);
                
            }
            catch (Exception ex) {
                throw new FluxzyException(
                    $"Impersonating “{host}” failed: {ex.Message}", ex)
                    {
                        TargetHost = host
                    };
            }

            return new SecureConnectionUpdateResult(true, secureStream, secureStream,
                secureStream.NegotiatedApplicationProtocol, clientHello?.Fingerprint);
        }
    }

    internal record SecureConnectionUpdateResult(
        bool IsSsl, Stream InStream, Stream OutStream,
        SslApplicationProtocol NegotiatedApplicationProtocol = default,
        TlsClientHelloFingerprint? ClientHello = null)
    {
        public bool IsSsl { get; } = IsSsl;

        public Stream InStream { get; } = InStream;

        public Stream OutStream { get; } = OutStream;

        public SslApplicationProtocol NegotiatedApplicationProtocol { get; } = NegotiatedApplicationProtocol;

        /// <summary>
        ///     The fingerprint of the ClientHello, when it was collected.
        /// </summary>
        public TlsClientHelloFingerprint? ClientHello { get; } = ClientHello;
    }
}
