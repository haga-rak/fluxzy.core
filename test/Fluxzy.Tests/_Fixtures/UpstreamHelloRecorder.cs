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
using Fluxzy.Core.ClientHello;

namespace Fluxzy.Tests._Fixtures
{
    /// <summary>
    ///     Makes the BouncyCastle engine of fluxzy open a TLS connection to a server that reads
    ///     the ClientHello and hangs up, and gives back that ClientHello as it was on the wire.
    ///     Nothing is negotiated, so any ClientHello can be looked at, including one that no
    ///     local server would accept.
    /// </summary>
    internal static class UpstreamHelloRecorder
    {
        public static readonly List<SslApplicationProtocol> Http2AndHttp11 = new() {
            SslApplicationProtocol.Http2, SslApplicationProtocol.Http11
        };

        /// <summary>
        ///     The records that carry the ClientHello sent for <paramref name="settings" />.
        /// </summary>
        public static async Task<byte[]> Record(
            AdvancedTlsSettings settings, string targetHost = "mirror.fluxzy.test",
            List<SslApplicationProtocol>? applicationProtocols = null,
            SslProtocols enabledSslProtocols = SslProtocols.None)
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);

            listener.Start();

            var serverSide = ReadClientHello(listener);

            using var client = new TcpClient();

            await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint) listener.LocalEndpoint).Port);

            var options = new SslConnectionBuilderOptions(
                targetHost, enabledSslProtocols, applicationProtocols ?? Http2AndHttp11,
                null, true, null, false, settings);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            try {
                await new BouncyCastleConnectionBuilder().AuthenticateAsClient(
                    client.GetStream(), options, _ => { }, timeout.Token);
            }
            catch (Exception) {
                // The server hangs up once it has the ClientHello.
            }

            return await serverSide;
        }

        public static Task<byte[]> Record(ClientHelloMirror mirror, string targetHost = "mirror.fluxzy.test")
        {
            return Record(new AdvancedTlsSettings { ClientHelloMirror = mirror }, targetHost);
        }

        public static TlsClientHelloFingerprint Fingerprint(byte[] records)
        {
            if (ClientHelloParser.TryParse(Handshake(records), out var view) != ClientHelloParseStatus.Success)
                throw new InvalidOperationException("A ClientHello that cannot be read");

            return TlsClientHelloFingerprint.Create(view);
        }

        /// <summary>
        ///     The ClientHello handshake message that <paramref name="records" /> carry.
        /// </summary>
        public static byte[] Handshake(byte[] records)
        {
            if (ClientHelloFraming.Inspect(records, out var frame) != ClientHelloParseStatus.Success)
                throw new InvalidOperationException("Not a whole ClientHello");

            var scratch = new byte[frame.HandshakeLength];

            if (!ClientHelloFraming.TryGetHandshake(records, frame, scratch, out var handshake))
                throw new InvalidOperationException("A ClientHello that cannot be put back together");

            return handshake.ToArray();
        }

        private static async Task<byte[]> ReadClientHello(TcpListener listener)
        {
            using var socket = await listener.AcceptSocketAsync();

            var received = new List<byte>();
            var buffer = new byte[16 * 1024];

            while (true) {
                var read = await socket.ReceiveAsync(buffer, SocketFlags.None);

                if (read == 0)
                    throw new InvalidOperationException("The connection ended before a whole ClientHello");

                received.AddRange(buffer.AsSpan(0, read).ToArray());

                var status = ClientHelloFraming.Inspect(received.ToArray(), out _);

                if (status == ClientHelloParseStatus.Success)
                    return received.ToArray();

                if (status != ClientHelloParseStatus.Incomplete)
                    throw new InvalidOperationException($"Not a ClientHello: {status}");
            }
        }
    }
}
