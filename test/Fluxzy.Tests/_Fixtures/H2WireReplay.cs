// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Clients.H2;
using Fluxzy.Clients.H2.Frames;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Xunit;

namespace Fluxzy.Tests._Fixtures
{
    /// <summary>
    ///     Sends to fluxzy, which mirrors the fingerprint of its client, the frames a client
    ///     wrote to https://localhost:9443, and returns what the remote received: an
    ///     <see cref="H2TranscriptRecorder" /> that stands for that server. Nothing of the
    ///     HTTP/2 writer of fluxzy is used on the client side.
    /// </summary>
    internal static class H2WireReplay
    {
        private const string Preface = "PRI * HTTP/2.0\r\n\r\nSM\r\n\r\n";

        /// <param name="acknowledgement">The frame the client acknowledged SETTINGS with</param>
        /// <param name="flights">
        ///     Frames written at once, each followed by the stream whose response is read to
        ///     the end before the next ones are written. The preface precedes the first.
        /// </param>
        public static async Task<IReadOnlyList<H2WireFrame>> Send(
            H2WireFrame acknowledgement, params (H2WireFrame[] Frames, int ResponseStream)[] flights)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var token = timeout.Token;

            await using var recorder = H2TranscriptRecorder.Start();

            var setting = FluxzySetting.CreateLocalRandomPort();

            setting.AddAlterationRules(new SkipRemoteCertificateValidationAction(), AnyFilter.Default);

            // The requests name localhost:9443: the recorder listens elsewhere.
            setting.AddAlterationRules(new SpoofDnsAction("127.0.0.1", recorder.Port), AnyFilter.Default);
            setting.AddAlterationRules(new MirrorClientFingerprintAction(), AnyFilter.Default);

            await using var proxy = new Proxy(setting);

            var endPoint = proxy.Run().First();

            using var tcpClient = new TcpClient();

            await tcpClient.ConnectAsync(endPoint.Address, endPoint.Port, token);

            await using var stream = await OpenTunnel(tcpClient.GetStream(), token);

            IEnumerable<byte> pending = Encoding.ASCII.GetBytes(Preface);

            foreach (var (frames, responseStream) in flights) {
                await stream.WriteAsync(pending.Concat(frames.SelectMany(f => f.ToBytes())).ToArray(), token);
                await stream.FlushAsync(token);

                await ReadResponse(stream, responseStream, acknowledgement, token);

                pending = Array.Empty<byte>();
            }

            // What would follow the last response, such as a WINDOW_UPDATE, gets the time to arrive.
            await Task.Delay(500, token);

            recorder.ThrowIfFaulted();

            return Assert.Single(recorder.Connections);
        }

        private static async Task<SslStream> OpenTunnel(NetworkStream network, CancellationToken token)
        {
            await network.WriteAsync(
                Encoding.ASCII.GetBytes("CONNECT localhost:9443 HTTP/1.1\r\nHost: localhost:9443\r\n\r\n"), token);

            var response = new StringBuilder();
            var one = new byte[1];

            while (!response.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal)) {
                if (await network.ReadAsync(one, token) == 0)
                    throw new EndOfStreamException();

                response.Append((char) one[0]);
            }

            Assert.StartsWith("HTTP/1.1 200", response.ToString());

            var stream = new SslStream(network, false, (_, _, _, _) => true);

            await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {
                TargetHost = "localhost",
                ApplicationProtocols = new List<SslApplicationProtocol> { SslApplicationProtocol.Http2 }
            }, token);

            Assert.Equal(SslApplicationProtocol.Http2, stream.NegotiatedApplicationProtocol);

            return stream;
        }

        /// <summary>
        ///     Reads until the response on a stream ends, and acknowledges the SETTINGS of
        ///     fluxzy when they come, with the frame the client acknowledged with.
        /// </summary>
        private static async Task ReadResponse(
            Stream stream, int streamIdentifier, H2WireFrame acknowledgement, CancellationToken token)
        {
            var header = new byte[9];

            for (;;) {
                if (!await H2TranscriptRecorder.ReadExact(stream, header, token))
                    throw new EndOfStreamException($"The connection ended before the response on {streamIdentifier}");

                var frame = new H2Frame(header);
                var body = new byte[frame.BodyLength];

                if (!await H2TranscriptRecorder.ReadExact(stream, body, token))
                    throw new EndOfStreamException();

                if (frame.BodyType == H2FrameType.Settings && !frame.Flags.HasFlag(HeaderFlags.Ack)) {
                    await stream.WriteAsync(acknowledgement.ToBytes(), token);
                    await stream.FlushAsync(token);
                }

                if (frame.BodyType == H2FrameType.RstStream || frame.BodyType == H2FrameType.Goaway)
                    throw new InvalidOperationException($"fluxzy answered with {frame.BodyType}");

                if (frame.StreamIdentifier == streamIdentifier && frame.Flags.HasFlag(HeaderFlags.EndStream)
                    && frame.BodyType is H2FrameType.Data or H2FrameType.Headers)
                    return;
            }
        }
    }
}
