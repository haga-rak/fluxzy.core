// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Clients.H2;
using Fluxzy.Clients.H2.Encoder;
using Fluxzy.Clients.H2.Encoder.Utils;
using Fluxzy.Clients.H2.Frames;
using Fluxzy.Core;

namespace Fluxzy.Tests._Fixtures
{
    /// <summary>
    ///     What one HTTP/2 connection showed of its client: the fingerprint read from the
    ///     frames up to the first request, and the stream of every request.
    /// </summary>
    internal sealed class H2RecordedConnection
    {
        private readonly List<int> _requestStreams = new();
        private readonly List<string> _firstRequestHeaderNames = new();

        public H2Fingerprint? Fingerprint { get; private set; }

        /// <summary>
        ///     The names of the headers of the first request, pseudo-headers included, in the
        ///     order received.
        /// </summary>
        public IReadOnlyList<string> FirstRequestHeaderNames => _firstRequestHeaderNames;

        public IReadOnlyList<int> RequestStreams {
            get
            {
                lock (_requestStreams) {
                    return _requestStreams.ToArray();
                }
            }
        }

        internal void AddRequest(int streamIdentifier)
        {
            lock (_requestStreams) {
                _requestStreams.Add(streamIdentifier);
            }
        }

        internal void SetFirstRequest(H2Fingerprint fingerprint, IEnumerable<string> headerNames)
        {
            _firstRequestHeaderNames.AddRange(headerNames);
            Fingerprint = fingerprint;
        }
    }

    /// <summary>
    ///     A local HTTP/2 server over TLS that records, for each connection, what the client
    ///     sent before and with its first request, and answers every request with an empty 200.
    /// </summary>
    internal sealed class H2FirstFlightRecorder : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly X509Certificate2 _certificate;
        private readonly CancellationTokenSource _cancellation = new();
        private readonly ConcurrentQueue<H2RecordedConnection> _connections = new();
        private readonly ConcurrentQueue<Exception> _errors = new();
        private readonly ConcurrentBag<Task> _connectionTasks = new();
        private readonly Task _acceptTask;

        private H2FirstFlightRecorder(TcpListener listener, X509Certificate2 certificate)
        {
            _listener = listener;
            _certificate = certificate;
            _acceptTask = AcceptLoop();
        }

        public int Port => ((IPEndPoint) _listener.LocalEndpoint).Port;

        public string BaseUrl => $"https://localhost:{Port}";

        /// <summary>
        ///     The connections received so far, in the order they sent their first request.
        /// </summary>
        public IReadOnlyList<H2RecordedConnection> Connections => _connections.ToArray();

        public static H2FirstFlightRecorder Start()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);

            listener.Start();

            return new H2FirstFlightRecorder(listener, InProcessHost.CreateSelfSignedCertificateForTesting());
        }

        /// <summary>
        ///     Fails when a connection could not be read as HTTP/2.
        /// </summary>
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

                await ServeHttp2(stream, token);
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

        private async Task ServeHttp2(Stream stream, CancellationToken token)
        {
            var preface = new byte[H2Constants.Preface.Length];

            if (!await ReadExact(stream, preface, token))
                return;

            if (!preface.AsSpan().SequenceEqual(H2Constants.Preface))
                throw new InvalidDataException("Not an HTTP/2 preface");

            // An empty SETTINGS frame: every value at its default.
            await stream.WriteAsync(BuildFrame(H2FrameType.Settings, HeaderFlags.None, 0, Array.Empty<byte>()), token);
            await stream.FlushAsync(token);

            var connection = new H2RecordedConnection();
            var decoder = new HPackDecoder(new DecodingContext(
                new Authority("localhost", Port, true), ArrayPoolMemoryProvider<char>.Default));

            var settings = new List<H2SettingValue>();
            var priorities = new List<H2PriorityValue>();
            var windowIncrement = 0u;
            var header = new byte[9];

            while (await ReadExact(stream, header, token)) {
                var frame = new H2Frame(header);
                var body = new byte[frame.BodyLength];

                if (!await ReadExact(stream, body, token))
                    return;

                var firstRequestSeen = connection.Fingerprint != null;

                switch (frame.BodyType) {
                    case H2FrameType.Settings when !frame.Flags.HasFlag(HeaderFlags.Ack):
                        if (!firstRequestSeen) {
                            for (var offset = 0; offset + 6 <= body.Length; offset += 6) {
                                settings.Add(new H2SettingValue(
                                    BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(offset)),
                                    BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(offset + 2))));
                            }
                        }

                        await stream.WriteAsync(BuildFrame(H2FrameType.Settings, HeaderFlags.Ack, 0, Array.Empty<byte>()), token);
                        await stream.FlushAsync(token);

                        break;

                    case H2FrameType.WindowUpdate when frame.StreamIdentifier == 0 && !firstRequestSeen:
                        windowIncrement = BinaryPrimitives.ReadUInt32BigEndian(body) & 0x7FFFFFFF;

                        break;

                    case H2FrameType.Priority when !firstRequestSeen:
                        priorities.Add(new H2PriorityValue(frame.StreamIdentifier, ReadPriority(body)));

                        break;

                    case H2FrameType.Headers:
                        if (!frame.Flags.HasFlag(HeaderFlags.EndHeaders))
                            throw new NotSupportedException("The recorder does not read CONTINUATION frames");

                        var block = body.AsMemory();
                        H2StreamPriority? headersPriority = null;

                        if (frame.Flags.HasFlag(HeaderFlags.Padded))
                            block = block.Slice(1, block.Length - 1 - body[0]);

                        if (frame.Flags.HasFlag(HeaderFlags.Priority)) {
                            headersPriority = ReadPriority(block.Span);
                            block = block.Slice(5);
                        }

                        // Every block goes through the decoder: it holds the state of the connection.
                        var names = decoder.DecodeTrailerFields(block.Span).Select(f => f.Name.ToString()).ToList();

                        if (!firstRequestSeen) {
                            connection.SetFirstRequest(
                                new H2Fingerprint(
                                    settings, windowIncrement, ReadOrder(names), priorities, headersPriority,
                                    frame.StreamIdentifier),
                                names);

                            _connections.Enqueue(connection);
                        }

                        connection.AddRequest(frame.StreamIdentifier);

                        if (frame.Flags.HasFlag(HeaderFlags.EndStream))
                            await Answer(stream, frame.StreamIdentifier, token);

                        break;

                    case H2FrameType.Data when frame.Flags.HasFlag(HeaderFlags.EndStream):
                        await Answer(stream, frame.StreamIdentifier, token);

                        break;

                    case H2FrameType.Goaway:
                        return;
                }
            }
        }

        private static H2PseudoHeaderOrder ReadOrder(IEnumerable<string> names)
        {
            var letters = names.TakeWhile(n => n.StartsWith(':')).Select(n => n[1]);

            return H2PseudoHeaderOrder.Parse(string.Join(",", letters));
        }

        private static H2StreamPriority ReadPriority(ReadOnlySpan<byte> data)
        {
            return new H2StreamPriority(
                data[4] + 1,
                BinaryPrimitives.ReadInt32BigEndian(data) & 0x7FFFFFFF,
                (data[0] & 0x80) != 0);
        }

        /// <summary>
        ///     ":status: 200" is entry 8 of the HPACK static table: a single byte.
        /// </summary>
        private static async Task Answer(Stream stream, int streamIdentifier, CancellationToken token)
        {
            await stream.WriteAsync(
                BuildFrame(H2FrameType.Headers, HeaderFlags.EndHeaders | HeaderFlags.EndStream, streamIdentifier,
                    new byte[] { 0x88 }), token);

            await stream.FlushAsync(token);
        }

        private static byte[] BuildFrame(H2FrameType type, HeaderFlags flags, int streamIdentifier, byte[] body)
        {
            var frame = new byte[9 + body.Length];

            new H2Frame(body.Length, type, flags, streamIdentifier).Write(frame);
            body.CopyTo(frame, 9);

            return frame;
        }

        private static async Task<bool> ReadExact(Stream stream, byte[] buffer, CancellationToken token)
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
