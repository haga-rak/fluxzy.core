// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Clients.Ssl;
using Fluxzy.Clients.Ssl.BouncyCastle;
using Fluxzy.Clients.Ssl.Mirror;
using Fluxzy.Core;
using Fluxzy.Tests._Fixtures;
using Fluxzy.Tests.UnitTests.ClientHello;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Xunit;
using static Fluxzy.Tests.UnitTests.ClientHello.ClientHelloBytes;

#pragma warning disable SYSLIB0039

namespace Fluxzy.Tests.UnitTests.Mirror
{
    /// <summary>
    ///     Whole handshakes with a local server, for the ClientHello of each captured client.
    /// </summary>
    public class MirroredHandshakeTests
    {
        private static async Task<SslConnection> Connect(int port, ClientHelloMirror mirror)
        {
            var client = new TcpClient();

            await client.ConnectAsync(IPAddress.Loopback, port);

            var options = new SslConnectionBuilderOptions(
                "localhost", SslProtocols.None, UpstreamHelloRecorder.Http2AndHttp11, null, true, null, false,
                new AdvancedTlsSettings { ClientHelloMirror = mirror });

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));

            return await new BouncyCastleConnectionBuilder().AuthenticateAsClient(
                client.GetStream(), options, _ => { }, timeout.Token);
        }

        public static TheoryData<string, bool, SslProtocols> Handshakes
        {
            get
            {
                var data = new TheoryData<string, bool, SslProtocols>();

                foreach (var row in (IEnumerable<object[]>) ClientHelloCapturesTests.AllCaptures) {
                    var name = (string) row[0];

                    foreach (var exact in new[] { false, true }) {
                        data.Add(name, exact, SslProtocols.Tls12);

                        // This client was captured with TLS 1.3 turned off.
                        if (name != "curl-tls12-http11")
                            data.Add(name, exact, SslProtocols.Tls13);
                    }
                }

                return data;
            }
        }

        [Theory]
        [MemberData(nameof(Handshakes))]
        public async Task The_Handshake_Completes_With_The_ClientHello_Of_A_Captured_Client(
            string name, bool exact, SslProtocols serverProtocol)
        {
            var client = ClientHelloCapturesTests.Fingerprint(ClientHelloCapturesTests.ReadCapture(name))!;
            var mirror = ClientHelloMirror.Create(client, BouncyCastleCapabilities.Instance, exact);

            await using var host = await InProcessHost.Create(null, true, HttpProtocols.Http1AndHttp2,
                kestrel => kestrel.ConfigureHttpsDefaults(https => https.SslProtocols = serverProtocol));

            using var connection = await Connect(host.Port, mirror);

            Assert.Equal(serverProtocol, connection.SslInfo.SslProtocol);

            // The server speaks both: it follows the ALPN of the client, HTTP/1.1 without one.
            var offersHttp2 = client.AlpnProtocols.Count > 0 && client.AlpnProtocols[0] == "h2";

            Assert.Equal(offersHttp2 ? SslApplicationProtocol.Http2 : SslApplicationProtocol.Http11,
                connection.ApplicationProtocol);
        }

        [Fact]
        public async Task A_HelloRetryRequest_Is_Answered()
        {
            // No key share at all: a TLS 1.3 server has to ask for one, and the ClientHello is
            // written a second time.
            var client = TlsClientHelloFingerprintTests.Create(Handshake(Body(
                Concat(
                    ServerName("localhost"),
                    Extension(0xFF01, 0x00),
                    SupportedGroups(0x001D, 0x0017),
                    SignatureAlgorithms(0x0804, 0x0403, 0x0401, 0x0805, 0x0806),
                    Alpn("h2", "http/1.1"),
                    Extension(4832, 0x00, 0x00),
                    SupportedVersions(0x0304),
                    KeyShare(0x22),
                    Extension(45, 0x01, 0x01)),
                new ushort[] { 0x1301, 0x1302, 0x1303 })));

            var mirror = ClientHelloMirror.Create(client, BouncyCastleCapabilities.Instance, false);

            Assert.Empty(mirror.KeyShareGroups);

            await using var host = await InProcessHost.Create(null, true, HttpProtocols.Http1AndHttp2);

            using var connection = await Connect(host.Port, mirror);

            Assert.Equal(SslProtocols.Tls13, connection.SslInfo.SslProtocol);
            Assert.Equal(SslApplicationProtocol.Http2, connection.ApplicationProtocol);
        }

        [Fact]
        public async Task A_Tls12_Client_Fails_On_A_Tls13_Server_As_It_Does_Itself()
        {
            var client = ClientHelloCapturesTests.Fingerprint(ClientHelloCapturesTests.ReadCapture("curl-tls12-http11"))!;
            var mirror = ClientHelloMirror.Create(client, BouncyCastleCapabilities.Instance, false);

            await using var host = await InProcessHost.Create(null, true, HttpProtocols.Http1AndHttp2,
                kestrel => kestrel.ConfigureHttpsDefaults(https => https.SslProtocols = SslProtocols.Tls13));

            var exception = await Assert.ThrowsAsync<ClientErrorException>(() => Connect(host.Port, mirror));

            Assert.Equal(NetworkErrorCodes.TlsHandshakeFailure, exception.ClientError.NetworkErrorCode);

            // Nothing was offered beyond what the engine negotiates: the mirror is not in question.
            Assert.Equal("Handshake with localhost has failed", exception.ClientError.Message);
        }

        [Fact]
        public async Task A_Failed_Handshake_Says_What_An_Exact_Mirror_Offered_Beyond_The_Engine()
        {
            // A client whose only group is one the engine does not have: whatever the server
            // does with it, the handshake cannot complete.
            var client = TlsClientHelloFingerprintTests.Create(Handshake(Body(
                Concat(
                    ServerName("localhost"),
                    SupportedGroups(0x11EB),
                    SignatureAlgorithms(0x0804, 0x0403, 0x0401),
                    SupportedVersions(0x0304),
                    KeyShare(0x22, (0x11EB, 1153))),
                new ushort[] { 0x1301, 0x1302 })));

            var mirror = ClientHelloMirror.Create(client, BouncyCastleCapabilities.Instance, true);

            Assert.True(mirror.KeepsFingerprint);
            Assert.Contains("group 0x11EB", mirror.Unsupported);

            await using var host = await InProcessHost.Create(null, true, HttpProtocols.Http1AndHttp2);

            var exception = await Assert.ThrowsAsync<ClientErrorException>(() => Connect(host.Port, mirror));

            Assert.Equal(NetworkErrorCodes.TlsHandshakeFailure, exception.ClientError.NetworkErrorCode);
            Assert.StartsWith("Handshake with localhost has failed. The ClientHello mirrored from the client",
                exception.ClientError.Message);
            Assert.Contains("group 0x11EB", exception.ClientError.Message);
            Assert.Contains(client.Ja4, exception.ClientError.Message);
        }
    }
}
