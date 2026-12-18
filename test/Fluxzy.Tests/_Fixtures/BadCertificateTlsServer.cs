// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace Fluxzy.Tests._Fixtures
{
    internal enum BadCertificateKind
    {
        /// <summary>
        ///     The certificate names the loopback host but its validity period is over.
        /// </summary>
        Expired,

        /// <summary>
        ///     The certificate is within its validity period but names another host.
        /// </summary>
        WrongHost,

        /// <summary>
        ///     The certificate names the loopback host and is signed with its own key.
        /// </summary>
        SelfSigned,

        /// <summary>
        ///     The certificate names the loopback host and is issued by an authority
        ///     that no trust store knows. Only the leaf is sent.
        /// </summary>
        UntrustedIssuer
    }

    /// <summary>
    ///     A loopback TLS server that completes the handshake with a certificate that a
    ///     client must reject. Reach it with https://127.0.0.1:{Port}/.
    /// </summary>
    internal sealed class BadCertificateTlsServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly X509Certificate2 _certificate;
        private readonly SslServerAuthenticationOptions _sslOptions;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;

        private BadCertificateTlsServer(TcpListener listener, X509Certificate2 certificate)
        {
            _listener = listener;
            _certificate = certificate;

            _sslOptions = new SslServerAuthenticationOptions {
                // offline: no chain building, so the server never looks anything up
                ServerCertificateContext = SslStreamCertificateContext.Create(certificate, null, offline: true)
            };

            _loop = AcceptLoop();
        }

        public int Port => ((IPEndPoint) _listener.LocalEndpoint).Port;

        public static BadCertificateTlsServer Start(BadCertificateKind kind)
        {
            var certificate = CreateCertificate(kind);
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();

            return new BadCertificateTlsServer(listener, certificate);
        }

        private static X509Certificate2 CreateCertificate(BadCertificateKind kind)
        {
            var now = DateTimeOffset.UtcNow;

            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

            using var certificate = kind switch {
                BadCertificateKind.Expired =>
                    CreateLeafRequest(key, loopback: true).CreateSelfSigned(now.AddDays(-30), now.AddDays(-1)),
                BadCertificateKind.WrongHost =>
                    CreateLeafRequest(key, loopback: false).CreateSelfSigned(now.AddDays(-1), now.AddDays(30)),
                BadCertificateKind.SelfSigned =>
                    CreateLeafRequest(key, loopback: true).CreateSelfSigned(now.AddDays(-1), now.AddDays(30)),
                BadCertificateKind.UntrustedIssuer =>
                    CreateIssuedByUnknownAuthority(key, now),
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
            };

            // SChannel cannot use an ephemeral private key: go through PKCS#12
            return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
        }

        private static CertificateRequest CreateLeafRequest(ECDsa key, bool loopback)
        {
            var hostName = loopback ? "localhost" : "wrong.host.fluxzy.invalid";

            var request = new CertificateRequest($"CN={hostName}", key, HashAlgorithmName.SHA256);
            var alternativeNames = new SubjectAlternativeNameBuilder();

            alternativeNames.AddDnsName(hostName);

            if (loopback) {
                alternativeNames.AddIpAddress(IPAddress.Loopback);
            }

            request.CertificateExtensions.Add(alternativeNames.Build());
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));

            request.CertificateExtensions.Add(
                new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));

            request.CertificateExtensions.Add(
                new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));

            return request;
        }

        private static X509Certificate2 CreateIssuedByUnknownAuthority(ECDsa key, DateTimeOffset now)
        {
            using var authorityKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

            var authorityRequest = new CertificateRequest(
                "CN=Fluxzy Tests Unknown Authority", authorityKey, HashAlgorithmName.SHA256);

            authorityRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));

            authorityRequest.CertificateExtensions.Add(
                new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));

            using var authority = authorityRequest.CreateSelfSigned(now.AddDays(-2), now.AddDays(60));

            using var leaf = CreateLeafRequest(key, loopback: true).Create(
                authority, now.AddDays(-1), now.AddDays(30), RandomNumberGenerator.GetBytes(16));

            return leaf.CopyWithPrivateKey(key);
        }

        private async Task AcceptLoop()
        {
            try {
                while (!_cts.IsCancellationRequested) {
                    var client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                    _ = HandleClient(client);
                }
            }
            catch {
                // shutting down
            }
        }

        private async Task HandleClient(TcpClient client)
        {
            try {
                using (client) {
                    await using var sslStream = new SslStream(client.GetStream(), false);

                    await sslStream.AuthenticateAsServerAsync(_sslOptions, _cts.Token).ConfigureAwait(false);

                    // A client that accepts the certificate gets an end of stream:
                    // wait for it to leave so that it never sees a reset instead.
                    var buffer = new byte[1024];

                    while (await sslStream.ReadAsync(buffer, _cts.Token).ConfigureAwait(false) > 0) {
                    }
                }
            }
            catch {
                // the client is expected to abort the handshake
            }
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();

            try {
                await _loop.ConfigureAwait(false);
            }
            catch {
                // ignore
            }

            _cts.Dispose();
            _certificate.Dispose();
        }
    }
}
