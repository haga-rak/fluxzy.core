// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Clients;
using Fluxzy.Core.ClientHello;
using Fluxzy.Misc.ResizableBuffers;

namespace Fluxzy.Core
{
    internal class ReverseProxyExchangeSourceProvider : ExchangeSourceProvider
    {
        private static readonly List<SslApplicationProtocol> H11Protocols =
            new() { SslApplicationProtocol.Http11 };

        private static readonly List<SslApplicationProtocol> H11AndH2Protocols =
            new() { SslApplicationProtocol.Http2, SslApplicationProtocol.Http11 };

        private readonly ICertificateProvider _certificateProvider;
        private readonly IIdProvider _idProvider;
        private readonly int? _reverseModeForcedPort;
        private readonly bool _serveH2;
        private readonly IExchangeContextBuilder _contextBuilder;
        private readonly ClientHelloCollector _clientHelloCollector;
        private readonly ClientH2FingerprintCollector _clientH2FingerprintCollector;

        private static readonly string TransparentExchangeConnectHeaderTemplate =
            $"CONNECT {{0}}:{{1}} HTTP/1.1\r\n" +
            $"Host: {{0}}:{{1}}\r\n" +
            $"\r\n";

        public ReverseProxyExchangeSourceProvider(ICertificateProvider certificateProvider, IIdProvider idProvider,
            int? reverseModeForcedPort, bool serveH2, IExchangeContextBuilder contextBuilder,
            ClientHelloCollector? clientHelloCollector = null,
            ClientH2FingerprintCollector? clientH2FingerprintCollector = null)
                : base(idProvider)
        {
            _clientHelloCollector = clientHelloCollector ?? ClientHelloCollector.Disabled;
            _clientH2FingerprintCollector = clientH2FingerprintCollector ?? ClientH2FingerprintCollector.Disabled;
            _certificateProvider = certificateProvider;
            _idProvider = idProvider;
            _reverseModeForcedPort = reverseModeForcedPort;
            _serveH2 = serveH2;
            _contextBuilder = contextBuilder;
        }

        public override async ValueTask<ExchangeSourceInitResult?> InitClientConnection(
            Stream stream,
            RsBuffer buffer,
            IPEndPoint localEndpoint, IPEndPoint remoteEndPoint,
            CancellationToken token)
        {
            // In reverse mode the exchange context is built after the handshake, and TLS is always
            // terminated here: whenever a rule needs the fingerprint, it is read in the handshake.
            var clientHello = await _clientHelloCollector.ReadInHandshakeAsync(stream, token).ConfigureAwait(false);

            var secureStream = new SslStream(clientHello?.Stream ?? stream, false);

            var authorityName =  (string?) null;

            // Note: In reverse mode the exchange context is only built after SNI is known,
            // so per-exchange ForceServeHttp11 (e.g. via ServeHttp11Action) cannot gate the
            // ALPN list here. H/2 availability is therefore controlled by the global
            // --serve-h2 (FluxzySetting.ServeH2) option, and by the rules that read the HTTP/2
            // fingerprint of the client, which can only be read from a client that speaks HTTP/2.
            var serveH2 = _serveH2 || _clientH2FingerprintCollector.OffersH2;
            var sslProtocols = SslProtocols.None;

            if (serveH2) {
                sslProtocols = SslProtocols.Tls12;

#if NET8_0_OR_GREATER
                sslProtocols |= SslProtocols.Tls13;
#endif
            }

            var sslServerAuthenticationOptions = new SslServerAuthenticationOptions {
                ApplicationProtocols = serveH2 ? H11AndH2Protocols : H11Protocols,
                EnabledSslProtocols = sslProtocols,
                ClientCertificateRequired = false,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                EncryptionPolicy = EncryptionPolicy.RequireEncryption,
                ServerCertificateSelectionCallback = (_, name) => {
                    var certificate = _certificateProvider.GetCertificate(string.IsNullOrWhiteSpace(name) ? "fluxzy.io" : name);
                    authorityName = name;
                    return certificate;
                }
            };

            await secureStream.AuthenticateAsServerAsync(sslServerAuthenticationOptions, token).ConfigureAwait(false);

            if (authorityName is null) {
                throw new FluxzyException("Unable to gather remote authority hostname");
            }

            var destinationPort = _reverseModeForcedPort ?? localEndpoint.Port;

            var authority = new Authority(authorityName, destinationPort, true);

            var contextBuilder = TunnelClientHello.Bind(_contextBuilder,
                clientHello?.Fingerprint == null
                    ? null
                    : new DownstreamConnectionState { ClientHello = clientHello.Fingerprint });

            var exchangeContext = await contextBuilder.Create(authority, true).ConfigureAwait(false);

            var receivedFromProxy = ITimingProvider.Default.Instant();
            var certStart = receivedFromProxy;
            var certEnd = receivedFromProxy;

            var formattedHeaders = string.Format(TransparentExchangeConnectHeaderTemplate,
                authorityName, destinationPort);

            var exchange = Exchange.CreateUntrackedExchange(_idProvider, exchangeContext,
                authority, formattedHeaders.AsMemory(), Stream.Null,
                ProxyConstants.AcceptTunnelResponseString.AsMemory(),
                Stream.Null, false, "HTTP/1.1", receivedFromProxy);

            exchange.Metrics.CreateCertStart = certStart;
            exchange.Metrics.CreateCertEnd = certEnd;

            // Select downstream pipe based on negotiated ALPN protocol
            IDownStreamPipe downStreamPipe;

            if (secureStream.NegotiatedApplicationProtocol == SslApplicationProtocol.Http2) {
                var fingerprintRecorder = _clientH2FingerprintCollector.Begin(ref contextBuilder);

                var h2Pipe = new H2DownStreamPipe(_idProvider, authority, secureStream, secureStream, contextBuilder,
                    fingerprintRecorder: fingerprintRecorder);

                using var rsBuffer = RsBuffer.Allocate(1024);
                await h2Pipe.Init(rsBuffer);
                downStreamPipe = h2Pipe;
            }
            else {
                downStreamPipe = new Http11DownStreamPipe(_idProvider, authority, secureStream, secureStream, contextBuilder);
            }

            return new ExchangeSourceInitResult(downStreamPipe, exchange);
        }
    }
}
