// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Clients.H2;
using Fluxzy.Clients.H2.Encoder;
using Fluxzy.Core;

namespace Fluxzy.Cli.Commands.TlsClients
{
    /// <summary>
    /// What an HTTP/2 client sent up to its first request
    /// </summary>
    internal sealed class Http2FirstRequest
    {
        public Http2FirstRequest(int streamIdentifier, H2Fingerprint? fingerprint, string header)
        {
            StreamIdentifier = streamIdentifier;
            Fingerprint = fingerprint;
            Header = header;
        }

        public int StreamIdentifier { get; }

        /// <summary>
        /// Null when the client sent more than a fingerprint holds
        /// </summary>
        public H2Fingerprint? Fingerprint { get; }

        /// <summary>
        /// The header of the request, written as the one of an HTTP/1.1 request
        /// </summary>
        public string Header { get; }
    }

    /// <summary>
    /// The HTTP/2 side of <see cref="TlsClientListener" />: reads a connection up to its first
    /// request and answers that request alone. The frames, the header block and the fingerprint
    /// are read with the frame reader, the HPACK decoder and the recorder of the proxy, so a
    /// fingerprint is the one a proxy gives to the same client.
    /// </summary>
    internal static class Http2FirstRequestReader
    {
        // What a client can send to a server that announced no setting
        private const int MaxFrameSize = 16384;

        private const int MaxHeaderBlockLength = 16 * 1024;

        private const int MaxDecodedHeaderLength = 256 * 1024;

        // SETTINGS, WINDOW_UPDATE and PRIORITY frames come before a request, never this many
        private const int MaxFrameCount = 256;

        /// <summary>
        /// Reads the preface of the client and its frames up to the end of the header block of
        /// its first request. The preface of a server and the acknowledgement of the settings
        /// are sent on the way.
        /// </summary>
        /// <exception cref="IOException">
        /// The client went away before its first request, or what it sent is not HTTP/2
        /// </exception>
        public static async Task<Http2FirstRequest> Read(Stream stream, CancellationToken token)
        {
            var preface = new byte[H2Constants.Preface.Length];

            await stream.ReadExactlyAsync(preface, token);

            if (!preface.AsSpan().SequenceEqual(H2Constants.Preface)) {
                throw new IOException("The client picked HTTP/2 and did not send its preface");
            }

            // The preface of a server is a SETTINGS frame: an empty one leaves every value at its default
            await WriteFrame(stream, H2FrameType.Settings, HeaderFlags.None, 0, ReadOnlyMemory<byte>.Empty, token);
            await stream.FlushAsync(token);

            var state = new DownstreamConnectionState();
            var recorder = new ClientH2FingerprintRecorder(state);

            using var reader = new H2FrameStreamReader(stream, MaxFrameSize);
            using var decoder = HPackDecoder.Create(new CodecSetting(), new Authority("localhost", 443, true));
            using var headerBlock = new MemoryStream();

            decoder.ReadsPseudoHeaderOrder = true;

            // The stream of the request whose header block is being received, 0 before it starts
            var requestStream = 0;

            try {
                for (var i = 0; i < MaxFrameCount; i++) {
                    var frame = await reader.ReadNextFrameAsync(token);

                    if (frame.IsEmpty || frame.BodyType == H2FrameType.Goaway) {
                        throw new EndOfStreamException("The client went away before its first request");
                    }

                    if (requestStream != 0) {
                        // Nothing comes between the frames of a header block (RFC 9113, 6.10)
                        if (frame.BodyType != H2FrameType.Continuation || frame.StreamIdentifier != requestStream) {
                            throw new IOException("A header block was interrupted");
                        }

                        if (!AppendContinuation(headerBlock, ref frame)) {
                            continue;
                        }
                    }
                    else {
                        switch (frame.BodyType) {
                            case H2FrameType.Settings when (frame.Flags & HeaderFlags.Ack) == 0:
                                recorder.OnSettings(frame);

                                await WriteFrame(
                                    stream, H2FrameType.Settings, HeaderFlags.Ack, 0, ReadOnlyMemory<byte>.Empty,
                                    token);

                                await stream.FlushAsync(token);

                                continue;

                            case H2FrameType.WindowUpdate when frame.StreamIdentifier == 0 && frame.BodyLength == 4:
                                recorder.OnConnectionWindowUpdate(frame.GetWindowUpdateFrame().WindowSizeIncrement);

                                continue;

                            case H2FrameType.Priority when frame.BodyLength == 5:
                                RecordPriority(recorder, ref frame);

                                continue;

                            case H2FrameType.Headers:
                                requestStream = frame.StreamIdentifier;

                                if (!AppendHeaders(recorder, headerBlock, ref frame)) {
                                    continue;
                                }

                                break;

                            default:
                                // Nothing else is part of what a client opens with
                                continue;
                        }
                    }

                    var header = Decode(decoder, headerBlock.GetBuffer().AsSpan(0, (int) headerBlock.Length));

                    recorder.Complete(decoder.PseudoHeaderOrder);

                    return new Http2FirstRequest(requestStream, state.ClientH2Fingerprint, header);
                }
            }
            catch (Exception ex) when (ex is not IOException and not OperationCanceledException) {
                // A frame or a header block that does not hold what it announces: the readers
                // fail in more than one way on it
                throw new IOException("What the client sent cannot be read as HTTP/2", ex);
            }

            throw new IOException("The client sent no request");
        }

        /// <summary>
        /// Answers the request of <paramref name="streamIdentifier" /> with a text page, and tells
        /// the client that no other request is answered on this connection.
        /// </summary>
        /// <remarks>
        /// The page is sent whole: it is far smaller than the window any client opens a stream
        /// with, 65535 bytes unless it says otherwise.
        /// </remarks>
        public static async Task WriteTextResponse(
            Stream stream, int streamIdentifier, ReadOnlyMemory<byte> body, CancellationToken token)
        {
            await WriteFrame(
                stream, H2FrameType.Headers,
                body.IsEmpty ? HeaderFlags.EndHeaders | HeaderFlags.EndStream : HeaderFlags.EndHeaders,
                streamIdentifier, EncodeResponseHeader(body.Length), token);

            while (!body.IsEmpty) {
                var chunk = body.Slice(0, Math.Min(body.Length, MaxFrameSize));

                body = body.Slice(chunk.Length);

                await WriteFrame(
                    stream, H2FrameType.Data, body.IsEmpty ? HeaderFlags.EndStream : HeaderFlags.None,
                    streamIdentifier, chunk, token);
            }

            // GOAWAY: the last stream that is answered, then NO_ERROR
            var goAway = new byte[8];

            BinaryPrimitives.WriteInt32BigEndian(goAway, streamIdentifier);

            await WriteFrame(stream, H2FrameType.Goaway, HeaderFlags.None, 0, goAway, token);
            await stream.FlushAsync(token);
        }

        private static void RecordPriority(ClientH2FingerprintRecorder recorder, ref H2FrameReadResult frame)
        {
            var priority = frame.GetPriorityFrame();

            recorder.OnPriority(
                priority.StreamIdentifier, priority.Exclusive, priority.StreamDependency, priority.Weight);
        }

        /// <summary>
        /// Returns true when the header block ends with this frame
        /// </summary>
        private static bool AppendHeaders(
            ClientH2FingerprintRecorder recorder, MemoryStream headerBlock, ref H2FrameReadResult frame)
        {
            var headers = frame.GetHeadersFrame();

            recorder.OnRequestHeaders(
                frame.StreamIdentifier,
                headers.Priority
                    ? new H2StreamPriority(headers.Weight + 1, headers.StreamDependency, headers.Exclusive)
                    : null);

            Append(headerBlock, headers.Data.Span);

            return headers.EndHeaders;
        }

        /// <summary>
        /// Returns true when the header block ends with this frame
        /// </summary>
        private static bool AppendContinuation(MemoryStream headerBlock, ref H2FrameReadResult frame)
        {
            var continuation = frame.GetContinuationFrame();

            Append(headerBlock, continuation.Data.Span);

            return continuation.EndHeaders;
        }

        private static void Append(MemoryStream headerBlock, ReadOnlySpan<byte> fragment)
        {
            if (headerBlock.Length + fragment.Length > MaxHeaderBlockLength) {
                throw new IOException("The header of the request is too large");
            }

            headerBlock.Write(fragment);
        }

        private static string Decode(HPackDecoder decoder, ReadOnlySpan<byte> headerBlock)
        {
            var buffer = ArrayPool<char>.Shared.Rent(MaxDecodedHeaderLength);

            try {
                return decoder.Decode(headerBlock, buffer).ToString();
            }
            finally {
                ArrayPool<char>.Shared.Return(buffer);
            }
        }

        /// <summary>
        /// The header block of the response. Each field is written as it is, without the HPACK
        /// encoder: ":status: 200" is entry 8 of the static table, and the others are literals
        /// without indexing whose name is an entry of the same table (RFC 7541, 6.2.2).
        /// </summary>
        private static byte[] EncodeResponseHeader(int contentLength)
        {
            using var block = new MemoryStream();

            block.WriteByte(0x88);

            WriteLiteral(block, 31, "text/plain; charset=utf-8");
            WriteLiteral(block, 28, contentLength.ToString(CultureInfo.InvariantCulture));
            WriteLiteral(block, 24, "no-store");

            return block.ToArray();
        }

        /// <param name="block"></param>
        /// <param name="nameIndex">The entry of the static table that holds the name, 15 or more</param>
        /// <param name="value">Shorter than 127 bytes</param>
        private static void WriteLiteral(MemoryStream block, int nameIndex, string value)
        {
            // An integer with a prefix of four bits (RFC 7541, 5.1), then a string without Huffman encoding
            block.WriteByte(0x0f);
            block.WriteByte((byte) (nameIndex - 15));
            block.WriteByte((byte) value.Length);
            block.Write(Encoding.ASCII.GetBytes(value));
        }

        private static async Task WriteFrame(
            Stream stream, H2FrameType type, HeaderFlags flags, int streamIdentifier, ReadOnlyMemory<byte> body,
            CancellationToken token)
        {
            var frame = new byte[9 + body.Length];

            new H2Frame(body.Length, type, flags, streamIdentifier).Write(frame);
            body.CopyTo(frame.AsMemory(9));

            await stream.WriteAsync(frame, token);
        }
    }
}
