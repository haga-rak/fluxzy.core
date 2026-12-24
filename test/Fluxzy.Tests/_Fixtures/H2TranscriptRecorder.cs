// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Clients.H2;
using Fluxzy.Clients.H2.Frames;

namespace Fluxzy.Tests._Fixtures
{
    /// <summary>
    ///     One HTTP/2 frame as it was on the wire.
    /// </summary>
    internal readonly record struct H2WireFrame(H2FrameType Type, int Flags, int Stream, string Payload)
    {
        public static H2WireFrame Parse(string hex)
        {
            var bytes = Convert.FromHexString(hex);
            var header = new H2Frame(bytes.AsSpan(0, 9));

            return new H2WireFrame(header.BodyType, (int) header.Flags, header.StreamIdentifier,
                Convert.ToHexString(bytes, 9, bytes.Length - 9).ToLowerInvariant());
        }

        public byte[] ToBytes()
        {
            var payload = Convert.FromHexString(Payload);
            var frame = new byte[9 + payload.Length];

            new H2Frame(payload.Length, Type, (HeaderFlags) Flags, Stream).Write(frame);
            payload.CopyTo(frame, 9);

            return frame;
        }

        public override string ToString()
        {
            return $"{Type} flags=0x{Flags:x2} stream={Stream} {Payload}";
        }
    }

    /// <summary>
    ///     A local HTTP/2 server over TLS that keeps every frame each connection sends, as it
    ///     was sent. It sends an empty SETTINGS frame as soon as the TLS handshake is over,
    ///     before it reads anything, and answers each request, when the request ends, with a
    ///     200 and a body of 90 bytes. It does not answer earlier: fluxzy stops sending the
    ///     body of a request whose response is already complete, and the frames of that body
    ///     would be missing from what is kept.
    /// </summary>
    internal sealed class H2TranscriptRecorder : IAsyncDisposable
    {
        private static readonly byte[] ResponseHeaders =
            new byte[] { 0x88, 0x0f, 0x10, 0x09 }.Concat(Encoding.ASCII.GetBytes("text/html")).ToArray();

        private static readonly byte[] ResponseBody = Encoding.ASCII.GetBytes(new string('a', 90));

        private readonly TcpListener _listener;
        private readonly X509Certificate2 _certificate;
        private readonly CancellationTokenSource _cancellation = new();
        private readonly ConcurrentQueue<ConcurrentQueue<H2WireFrame>> _connections = new();
        private readonly ConcurrentQueue<Exception> _errors = new();
        private readonly ConcurrentBag<Task> _connectionTasks = new();
        private readonly Task _acceptTask;

        private H2TranscriptRecorder(TcpListener listener, X509Certificate2 certificate)
        {
            _listener = listener;
            _certificate = certificate;
            _acceptTask = AcceptLoop();
        }

        public int Port => ((IPEndPoint) _listener.LocalEndpoint).Port;

        /// <summary>
        ///     The frames received so far, connection by connection.
        /// </summary>
        public IReadOnlyList<IReadOnlyList<H2WireFrame>> Connections =>
            _connections.Select(c => (IReadOnlyList<H2WireFrame>) c.ToArray()).ToArray();

        public static H2TranscriptRecorder Start()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);

            listener.Start();

            return new H2TranscriptRecorder(listener, InProcessHost.CreateSelfSignedCertificateForTesting());
        }

        public void ThrowIfFaulted()
        {
            if (_errors.TryPeek(out var error))
                throw new InvalidOperationException("A connection to the recorder failed", error);
        }

        public async ValueTask DisposeAsync()
        {
            _cancellation.Cancel();
            _listener.Stop();

            try {
                await Task.WhenAll(_connectionTasks.Append(_acceptTask)).WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch {
                // The outcome of the connections is in _errors.
            }

            _cancellation.Dispose();
            _certificate.Dispose();
        }

        private async Task AcceptLoop()
        {
            try {
                while (!_cancellation.IsCancellationRequested) {
                    var client = await _listener.AcceptTcpClientAsync(_cancellation.Token);

                    _connectionTasks.Add(Serve(client));
                }
            }
            catch (Exception) when (_cancellation.IsCancellationRequested) {
            }
            catch (Exception e) {
                _errors.Enqueue(e);
            }
        }

        private async Task Serve(TcpClient client)
        {
            var token = _cancellation.Token;

            try {
                using var _ = client;

                await using var stream = new SslStream(client.GetStream(), false);

                await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions {
                    ServerCertificate = _certificate,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    ApplicationProtocols = new List<SslApplicationProtocol> { SslApplicationProtocol.Http2 }
                }, token);

                await stream.WriteAsync(new H2WireFrame(H2FrameType.Settings, 0, 0, string.Empty).ToBytes(), token);
                await stream.FlushAsync(token);

                var preface = new byte[H2Constants.Preface.Length];

                if (!await ReadExact(stream, preface, token))
                    return;

                if (!preface.AsSpan().SequenceEqual(H2Constants.Preface))
                    throw new InvalidDataException("Not an HTTP/2 preface");

                var frames = new ConcurrentQueue<H2WireFrame>();

                _connections.Enqueue(frames);

                var header = new byte[9];
                var headersEndStream = false;

                while (await ReadExact(stream, header, token)) {
                    var frame = new H2Frame(header);
                    var body = new byte[frame.BodyLength];

                    if (!await ReadExact(stream, body, token))
                        return;

                    frames.Enqueue(new H2WireFrame(
                        frame.BodyType, (int) frame.Flags, frame.StreamIdentifier,
                        Convert.ToHexString(body).ToLowerInvariant()));

                    if (frame.BodyType == H2FrameType.Settings && !frame.Flags.HasFlag(HeaderFlags.Ack)) {
                        await stream.WriteAsync(
                            new H2WireFrame(H2FrameType.Settings, (int) HeaderFlags.Ack, 0, string.Empty).ToBytes(),
                            token);
                    }

                    // A header block is contiguous: what HEADERS said of the end of the
                    // stream holds until the frame that ends the block.
                    if (frame.BodyType == H2FrameType.Headers)
                        headersEndStream = frame.Flags.HasFlag(HeaderFlags.EndStream);

                    var requestEnded = frame.BodyType switch {
                        H2FrameType.Headers or H2FrameType.Continuation =>
                            headersEndStream && frame.Flags.HasFlag(HeaderFlags.EndHeaders),
                        H2FrameType.Data => frame.Flags.HasFlag(HeaderFlags.EndStream),
                        _ => false
                    };

                    if (requestEnded) {
                        await stream.WriteAsync(new H2WireFrame(
                            H2FrameType.Headers, (int) HeaderFlags.EndHeaders, frame.StreamIdentifier,
                            Convert.ToHexString(ResponseHeaders)).ToBytes(), token);

                        await stream.WriteAsync(new H2WireFrame(
                            H2FrameType.Data, (int) HeaderFlags.EndStream, frame.StreamIdentifier,
                            Convert.ToHexString(ResponseBody)).ToBytes(), token);
                    }

                    await stream.FlushAsync(token);
                }
            }
            catch (Exception) when (token.IsCancellationRequested) {
            }
            catch (IOException) {
                // The client went away.
            }
            catch (Exception e) {
                _errors.Enqueue(e);
            }
        }

        internal static async Task<bool> ReadExact(Stream stream, byte[] buffer, CancellationToken token)
        {
            var offset = 0;

            while (offset < buffer.Length) {
                var read = await stream.ReadAsync(buffer.AsMemory(offset), token);

                if (read == 0)
                    return false;

                offset += read;
            }

            return true;
        }
    }
}
