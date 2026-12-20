// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Clients.H2;
using Fluxzy.Clients.H2.Encoder;
using Fluxzy.Clients.H2.Encoder.Utils;
using Fluxzy.Clients.Ssl;
using Fluxzy.Clients.Ssl.BouncyCastle;
using Fluxzy.Core;

namespace Fluxzy.Tests._Fixtures
{
    internal sealed class H2ShapedResponse
    {
        public H2ShapedResponse(
            int streamIdentifier, int statusCode, IReadOnlyList<KeyValuePair<string, string>> headers, byte[] body)
        {
            StreamIdentifier = streamIdentifier;
            StatusCode = statusCode;
            Headers = headers;
            Body = body;
        }

        /// <summary>
        ///     The stream the request was sent on.
        /// </summary>
        public int StreamIdentifier { get; }

        public int StatusCode { get; }

        public IReadOnlyList<KeyValuePair<string, string>> Headers { get; }

        public byte[] Body { get; }

        public string BodyText => Encoding.UTF8.GetString(Body);
    }

    /// <summary>
    ///     An HTTP/2 client whose first frames are chosen by the test. It sends the preface, the
    ///     SETTINGS, the WINDOW_UPDATE and the PRIORITY frames of an <see cref="H2Fingerprint" />
    ///     as soon as it is connected, then each request with the pseudo-header order and the
    ///     priority of that fingerprint, starting at its first stream.
    ///     The frames it sends are written here, without the HTTP/2 writer of fluxzy: header
    ///     fields are plain literals, never indexed and never Huffman encoded.
    ///     Requests are sent one at a time. The certificate it gets is not validated.
    /// </summary>
    internal sealed class H2ShapedClient : IAsyncDisposable
    {
        private const int DefaultMaxFrameSize = 16384;

        private static readonly byte[] Preface = Encoding.ASCII.GetBytes("PRI * HTTP/2.0\r\n\r\nSM\r\n\r\n");

        private readonly TcpClient? _tcpClient;
        private readonly IDisposable? _tlsConnection;
        private readonly Stream _stream;
        private readonly string _authority;
        private readonly H2Fingerprint _fingerprint;
        private readonly HPackDecoder _decoder;
        private readonly CancellationTokenSource _timeout = new(TimeSpan.FromSeconds(30));

        private int _nextStreamIdentifier;

        private H2ShapedClient(
            TcpClient? tcpClient, IDisposable? tlsConnection, Stream stream, string host, int port,
            H2Fingerprint fingerprint)
        {
            _tcpClient = tcpClient;
            _tlsConnection = tlsConnection;
            _stream = stream;
            _authority = port == 443 ? host : $"{host}:{port}";
            _fingerprint = fingerprint;
            _nextStreamIdentifier = fingerprint.FirstStreamIdentifier;

            _decoder = new HPackDecoder(new DecodingContext(
                new Authority(host, port, true), ArrayPoolMemoryProvider<char>.Default));
        }

        /// <summary>
        ///     Opens a tunnel to <paramref name="host" /> through a proxy and sends the first
        ///     frames. With <paramref name="tlsSettings" />, the ClientHello is chosen as well.
        /// </summary>
        /// <param name="proxy"></param>
        /// <param name="host"></param>
        /// <param name="port"></param>
        /// <param name="fingerprint"></param>
        /// <param name="tlsSettings"></param>
        /// <param name="extraSettings">
        ///     Sent after the settings of the fingerprint, in the same frame: a way to send more
        ///     settings than a fingerprint holds.
        /// </param>
        public static async Task<H2ShapedClient> Connect(
            IPEndPoint proxy, string host, int port, H2Fingerprint fingerprint,
            AdvancedTlsSettings? tlsSettings = null, IEnumerable<H2SettingValue>? extraSettings = null)
        {
            var tcpClient = new TcpClient();

            try {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

                await tcpClient.ConnectAsync(proxy.Address, proxy.Port, timeout.Token);

                var stream = tcpClient.GetStream();

                await stream.WriteAsync(Encoding.ASCII.GetBytes(
                    $"CONNECT {host}:{port} HTTP/1.1\r\nHost: {host}:{port}\r\n\r\n"), timeout.Token);

                var connectResponse = await ReadHttp11Header(stream, timeout.Token);

                if (!connectResponse.StartsWith("HTTP/1.1 200", StringComparison.Ordinal))
                    throw new InvalidOperationException($"The proxy refused the tunnel: {connectResponse}");

                return await Start(tcpClient, host, port, fingerprint, tlsSettings, extraSettings, timeout.Token);
            }
            catch {
                tcpClient.Dispose();

                throw;
            }
        }

        /// <summary>
        ///     The same, to a TLS server without a proxy in between.
        /// </summary>
        public static async Task<H2ShapedClient> ConnectDirect(
            IPEndPoint server, string host, H2Fingerprint fingerprint, AdvancedTlsSettings? tlsSettings = null)
        {
            var tcpClient = new TcpClient();

            try {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

                await tcpClient.ConnectAsync(server.Address, server.Port, timeout.Token);

                return await Start(tcpClient, host, server.Port, fingerprint, tlsSettings, null, timeout.Token);
            }
            catch {
                tcpClient.Dispose();

                throw;
            }
        }

        /// <summary>
        ///     Sends the first frames on a connection that is already open and has picked
        ///     HTTP/2. The stream is closed with the client.
        /// </summary>
        public static async Task<H2ShapedClient> Over(
            Stream stream, string host, int port, H2Fingerprint fingerprint, CancellationToken token)
        {
            var client = new H2ShapedClient(null, null, stream, host, port, fingerprint);

            await stream.WriteAsync(BuildFirstFlight(fingerprint), token);
            await stream.FlushAsync(token);

            return client;
        }

        /// <summary>
        ///     Sends a GET on the next stream and reads its response to the end.
        ///     <paramref name="headers" /> follow the pseudo-headers, in the order and with
        ///     the names given.
        /// </summary>
        public async Task<H2ShapedResponse> Get(
            string path, IEnumerable<KeyValuePair<string, string>>? headers = null)
        {
            var token = _timeout.Token;
            var streamIdentifier = _nextStreamIdentifier;

            _nextStreamIdentifier += 2;

            await _stream.WriteAsync(BuildRequest(streamIdentifier, path, headers), token);
            await _stream.FlushAsync(token);

            return await ReadResponse(streamIdentifier, token);
        }

        public async ValueTask DisposeAsync()
        {
            try {
                await _stream.DisposeAsync();
            }
            catch {
                // The other side may already have closed.
            }

            _tlsConnection?.Dispose();
            _tcpClient?.Dispose();
            _decoder.Dispose();
            _timeout.Dispose();
        }

        /// <summary>
        ///     The bytes sent before the first request: the preface, one SETTINGS frame, the
        ///     WINDOW_UPDATE of the connection when there is one, then the PRIORITY frames.
        /// </summary>
        internal static byte[] BuildFirstFlight(
            H2Fingerprint fingerprint, IEnumerable<H2SettingValue>? extraSettings = null)
        {
            using var result = new MemoryStream();

            result.Write(Preface);

            var values = fingerprint.Settings.Concat(extraSettings ?? Enumerable.Empty<H2SettingValue>()).ToList();
            var settings = new byte[values.Count * 6];

            for (var i = 0; i < values.Count; i++) {
                BinaryPrimitives.WriteUInt16BigEndian(settings.AsSpan(i * 6), values[i].Identifier);
                BinaryPrimitives.WriteUInt32BigEndian(settings.AsSpan(i * 6 + 2), values[i].Value);
            }

            WriteFrame(result, H2FrameType.Settings, 0, 0, settings);

            if (fingerprint.ConnectionWindowIncrement != 0) {
                var increment = new byte[4];

                BinaryPrimitives.WriteUInt32BigEndian(increment, fingerprint.ConnectionWindowIncrement);
                WriteFrame(result, H2FrameType.WindowUpdate, 0, 0, increment);
            }

            foreach (var priority in fingerprint.Priorities) {
                WriteFrame(result, H2FrameType.Priority, 0, priority.StreamIdentifier,
                    BuildPriority(priority.Priority));
            }

            return result.ToArray();
        }

        private static async Task<H2ShapedClient> Start(
            TcpClient tcpClient, string host, int port, H2Fingerprint fingerprint,
            AdvancedTlsSettings? tlsSettings, IEnumerable<H2SettingValue>? extraSettings, CancellationToken token)
        {
            Stream stream;
            IDisposable? tlsConnection = null;
            SslApplicationProtocol protocol;

            if (tlsSettings != null) {
                var options = new SslConnectionBuilderOptions(
                    host, SslProtocols.None, UpstreamHelloRecorder.Http2AndHttp11, null, true, null, false,
                    tlsSettings);

                var connection = await new BouncyCastleConnectionBuilder().AuthenticateAsClient(
                    tcpClient.GetStream(), options, _ => { }, token);

                tlsConnection = connection;
                stream = connection.Stream;
                protocol = connection.ApplicationProtocol;
            }
            else {
                var sslStream = new SslStream(tcpClient.GetStream(), false, (_, _, _, _) => true);

                await sslStream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {
                    TargetHost = host,
                    ApplicationProtocols = UpstreamHelloRecorder.Http2AndHttp11
                }, token);

                stream = sslStream;
                protocol = sslStream.NegotiatedApplicationProtocol;
            }

            if (protocol != SslApplicationProtocol.Http2) {
                await stream.DisposeAsync();
                tlsConnection?.Dispose();

                throw new H2NotNegotiatedException(protocol);
            }

            var client = new H2ShapedClient(tcpClient, tlsConnection, stream, host, port, fingerprint);

            await stream.WriteAsync(BuildFirstFlight(fingerprint, extraSettings), token);
            await stream.FlushAsync(token);

            return client;
        }

        private byte[] BuildRequest(
            int streamIdentifier, string path, IEnumerable<KeyValuePair<string, string>>? headers)
        {
            using var block = new MemoryStream();

            var priority = _fingerprint.HeadersPriority;

            if (priority.HasValue)
                block.Write(BuildPriority(priority.Value));

            for (var position = 0; position < 4; position++) {
                switch (_fingerprint.PseudoHeaderOrder[position]) {
                    case H2PseudoHeader.Method:
                        WriteField(block, ":method", "GET");

                        break;

                    case H2PseudoHeader.Scheme:
                        WriteField(block, ":scheme", "https");

                        break;

                    case H2PseudoHeader.Path:
                        WriteField(block, ":path", path);

                        break;

                    case H2PseudoHeader.Authority:
                        WriteField(block, ":authority", _authority);

                        break;
                }
            }

            foreach (var header in headers ?? Enumerable.Empty<KeyValuePair<string, string>>()) {
                WriteField(block, header.Key, header.Value);
            }

            if (block.Length > DefaultMaxFrameSize)
                throw new NotSupportedException("This client does not split a header block");

            // END_STREAM | END_HEADERS, and PRIORITY when the frame carries one.
            var flags = (byte) (0x1 | 0x4 | (priority.HasValue ? 0x20 : 0));

            using var result = new MemoryStream();

            WriteFrame(result, H2FrameType.Headers, flags, streamIdentifier, block.ToArray());

            return result.ToArray();
        }

        private async Task<H2ShapedResponse> ReadResponse(int streamIdentifier, CancellationToken token)
        {
            var frameHeader = new byte[9];
            var headerBlock = new MemoryStream();
            var body = new MemoryStream();
            var headerBlockEndsStream = false;
            var headerBlockStream = 0;

            List<KeyValuePair<string, string>>? headers = null;

            while (true) {
                await ReadExact(frameHeader, token);

                var length = (frameHeader[0] << 16) | (frameHeader[1] << 8) | frameHeader[2];
                var type = (H2FrameType) frameHeader[3];
                var flags = frameHeader[4];
                var frameStream = BinaryPrimitives.ReadInt32BigEndian(frameHeader.AsSpan(5)) & 0x7FFFFFFF;
                var payload = new byte[length];

                await ReadExact(payload, token);

                switch (type) {
                    case H2FrameType.Settings when (flags & 0x1) == 0:
                        await Send(H2FrameType.Settings, 0x1, 0, Array.Empty<byte>(), token);

                        break;

                    case H2FrameType.Ping when (flags & 0x1) == 0:
                        await Send(H2FrameType.Ping, 0x1, 0, payload, token);

                        break;

                    case H2FrameType.Goaway:
                        throw new IOException(
                            $"GOAWAY, error {BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(4))}: " +
                            Encoding.UTF8.GetString(payload, 8, payload.Length - 8));

                    case H2FrameType.RstStream when frameStream == streamIdentifier:
                        throw new IOException(
                            $"RST_STREAM on stream {frameStream}, error {BinaryPrimitives.ReadUInt32BigEndian(payload)}");

                    case H2FrameType.Headers:
                    case H2FrameType.Continuation:
                        var fragment = payload.AsMemory();

                        if (type == H2FrameType.Headers) {
                            headerBlock.SetLength(0);
                            headerBlockStream = frameStream;
                            headerBlockEndsStream = (flags & 0x1) != 0;

                            fragment = WithoutPadding(fragment, flags);

                            if ((flags & 0x20) != 0)
                                fragment = fragment.Slice(5);
                        }

                        headerBlock.Write(fragment.Span);

                        if ((flags & 0x4) == 0)
                            break;

                        // Every block goes through the decoder: it holds the state of the connection.
                        var fields = _decoder.DecodeTrailerFields(headerBlock.ToArray())
                                             .Select(f => new KeyValuePair<string, string>(
                                                 f.Name.ToString(), f.Value.ToString()))
                                             .ToList();

                        if (headerBlockStream != streamIdentifier)
                            break;

                        // An interim response, or the trailers, are not the response header.
                        if (headers == null && fields.Count > 0 && fields[0].Key == ":status"
                            && !fields[0].Value.StartsWith('1'))
                            headers = fields;

                        if (headerBlockEndsStream)
                            return BuildResponse(streamIdentifier, headers, body);

                        break;

                    case H2FrameType.Data when frameStream == streamIdentifier:
                        body.Write(WithoutPadding(payload, flags).Span);

                        if ((flags & 0x1) != 0)
                            return BuildResponse(streamIdentifier, headers, body);

                        if (length > 0) {
                            var increment = new byte[4];

                            BinaryPrimitives.WriteInt32BigEndian(increment, length);

                            await Send(H2FrameType.WindowUpdate, 0, 0, increment, token);
                            await Send(H2FrameType.WindowUpdate, 0, streamIdentifier, increment, token);
                        }

                        break;
                }
            }
        }

        /// <summary>
        ///     The payload of a HEADERS or DATA frame without its padding, when it has one.
        /// </summary>
        private static Memory<byte> WithoutPadding(Memory<byte> payload, byte flags)
        {
            return (flags & 0x8) == 0 ? payload : payload.Slice(1, payload.Length - 1 - payload.Span[0]);
        }

        private static H2ShapedResponse BuildResponse(
            int streamIdentifier, List<KeyValuePair<string, string>>? headers, MemoryStream body)
        {
            if (headers == null)
                throw new IOException($"Stream {streamIdentifier} ended without a response header");

            return new H2ShapedResponse(
                streamIdentifier, int.Parse(headers[0].Value), headers.Skip(1).ToList(), body.ToArray());
        }

        private async Task Send(
            H2FrameType type, byte flags, int streamIdentifier, byte[] payload, CancellationToken token)
        {
            using var frame = new MemoryStream();

            WriteFrame(frame, type, flags, streamIdentifier, payload);

            await _stream.WriteAsync(frame.ToArray(), token);
            await _stream.FlushAsync(token);
        }

        private async Task ReadExact(byte[] buffer, CancellationToken token)
        {
            var offset = 0;

            while (offset < buffer.Length) {
                var read = await _stream.ReadAsync(buffer.AsMemory(offset), token);

                if (read == 0)
                    throw new IOException("The connection ended before the response was complete");

                offset += read;
            }
        }

        private static void WriteFrame(
            Stream destination, H2FrameType type, byte flags, int streamIdentifier, byte[] payload)
        {
            Span<byte> header = stackalloc byte[9];

            header[0] = (byte) (payload.Length >> 16);
            header[1] = (byte) (payload.Length >> 8);
            header[2] = (byte) payload.Length;
            header[3] = (byte) type;
            header[4] = flags;

            BinaryPrimitives.WriteInt32BigEndian(header.Slice(5), streamIdentifier);

            destination.Write(header);
            destination.Write(payload);
        }

        /// <summary>
        ///     The exclusive bit and the stream dependency on four bytes, then the weight minus one.
        /// </summary>
        private static byte[] BuildPriority(H2StreamPriority priority)
        {
            var result = new byte[5];

            BinaryPrimitives.WriteUInt32BigEndian(
                result, (uint) priority.StreamDependency | (priority.Exclusive ? 0x80000000 : 0));

            result[4] = (byte) (priority.Weight - 1);

            return result;
        }

        /// <summary>
        ///     A literal header field without indexing, with a new name (RFC 7541, 6.2.2).
        /// </summary>
        private static void WriteField(Stream destination, string name, string value)
        {
            destination.WriteByte(0);
            WriteString(destination, name);
            WriteString(destination, value);
        }

        /// <summary>
        ///     A string literal without Huffman encoding: its length as an integer with a prefix
        ///     of seven bits (RFC 7541, 5.1), then its bytes.
        /// </summary>
        private static void WriteString(Stream destination, string text)
        {
            var bytes = Encoding.ASCII.GetBytes(text);
            var length = bytes.Length;

            if (length < 127) {
                destination.WriteByte((byte) length);
            }
            else {
                destination.WriteByte(127);
                length -= 127;

                while (length >= 128) {
                    destination.WriteByte((byte) ((length % 128) | 128));
                    length /= 128;
                }

                destination.WriteByte((byte) length);
            }

            destination.Write(bytes);
        }

        /// <summary>
        ///     Reads up to the blank line, one byte at a time so as not to take from what follows.
        /// </summary>
        private static async Task<string> ReadHttp11Header(Stream stream, CancellationToken token)
        {
            var result = new StringBuilder();
            var buffer = new byte[1];

            while (!result.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal)) {
                if (await stream.ReadAsync(buffer, token) == 0)
                    throw new IOException($"The connection ended in the middle of a header: {result}");

                result.Append((char) buffer[0]);
            }

            return result.ToString();
        }
    }

    /// <summary>
    ///     The server did not pick HTTP/2 in the TLS handshake.
    /// </summary>
    internal sealed class H2NotNegotiatedException : Exception
    {
        public H2NotNegotiatedException(SslApplicationProtocol negotiated)
            : base($"The server did not pick h2 (it picked \"{negotiated}\")")
        {
            Negotiated = negotiated;
        }

        public SslApplicationProtocol Negotiated { get; }
    }
}
