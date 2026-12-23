// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Cli.Commands.TlsClients;
using Fluxzy.Clients.H2;
using Fluxzy.Tests._Fixtures;
using Xunit;

namespace Fluxzy.Tests.Cli
{
    /// <summary>
    ///     The HTTP/2 side of fluxzy tls-client listen, given the bytes of a client.
    /// </summary>
    public class Http2FirstRequestReaderTests
    {
        private const string FirefoxH2 = "1:65536;2:0;4:131072;5:16384|12517377|0|m,p,a,s";

        // :method GET, :path /, :authority localhost and :scheme https, in the order of Firefox.
        // The first, the second and the last are entries of the static table of HPACK, the third
        // is a literal whose name is one.
        private static readonly byte[] PseudoHeaders = Concat(
            new byte[] { 0x82, 0x84, 0x01, 0x09 }, Encoding.ASCII.GetBytes("localhost"), new byte[] { 0x87 });

        // A literal with a new name
        private static readonly byte[] UserAgent = Concat(
            new byte[] { 0x00, 0x0a }, Encoding.ASCII.GetBytes("user-agent"),
            new byte[] { 0x09 }, Encoding.ASCII.GetBytes("probe/1.0"));

        private static byte[] Concat(params byte[][] parts)
        {
            return parts.SelectMany(p => p).ToArray();
        }

        private static byte[] Frame(H2FrameType type, HeaderFlags flags, int streamIdentifier, params byte[] body)
        {
            var frame = new byte[9 + body.Length];

            new H2Frame(body.Length, type, flags, streamIdentifier).Write(frame);
            body.CopyTo(frame, 9);

            return frame;
        }

        private static byte[] FirstFlight(string fingerprint = FirefoxH2)
        {
            return H2ShapedClient.BuildFirstFlight(H2Fingerprint.Parse(fingerprint));
        }

        private static List<(H2FrameType Type, HeaderFlags Flags, int Stream, byte[] Body)> Frames(byte[] data)
        {
            var result = new List<(H2FrameType, HeaderFlags, int, byte[])>();

            for (var offset = 0; offset < data.Length;) {
                var header = new H2Frame(data.AsSpan(offset, 9));

                result.Add((header.BodyType, header.Flags, header.StreamIdentifier,
                    data.AsSpan(offset + 9, header.BodyLength).ToArray()));

                offset += 9 + header.BodyLength;
            }

            return result;
        }

        [Fact]
        public async Task A_Request_In_One_Frame_Gives_The_Fingerprint_And_The_Header()
        {
            var stream = new ScriptedStream(Concat(
                FirstFlight(),
                Frame(H2FrameType.Headers, HeaderFlags.EndHeaders | HeaderFlags.EndStream, 1,
                    Concat(PseudoHeaders, UserAgent))));

            var request = await Http2FirstRequestReader.Read(stream, CancellationToken.None);

            Assert.Equal(1, request.StreamIdentifier);
            Assert.Equal(H2Fingerprint.Parse(FirefoxH2), request.Fingerprint);
            Assert.Null(request.Fingerprint!.HeadersPriority);
            Assert.Contains("\r\nuser-agent: probe/1.0\r\n", request.Header, StringComparison.OrdinalIgnoreCase);

            // The preface of a server, then the acknowledgement of the settings of the client
            Assert.Equal(new[] {
                (H2FrameType.Settings, HeaderFlags.None, 0, 0),
                (H2FrameType.Settings, HeaderFlags.Ack, 0, 0)
            }, Frames(stream.Written).Select(f => (f.Type, f.Flags, f.Stream, f.Body.Length)));
        }

        [Fact]
        public async Task A_Padded_Request_With_A_Priority_Spread_Over_Continuation_Frames_Is_Read_Whole()
        {
            // One byte of padding length, the priority (not exclusive, stream 0, weight 42), the
            // start of the header block, then the padding
            var headers = Concat(
                new byte[] { 0x03 }, new byte[] { 0x00, 0x00, 0x00, 0x00, 41 },
                PseudoHeaders.Take(5).ToArray(), new byte[3]);

            var stream = new ScriptedStream(Concat(
                FirstFlight(),
                Frame(H2FrameType.Headers, HeaderFlags.Padded | HeaderFlags.Priority, 3, headers),
                Frame(H2FrameType.Continuation, HeaderFlags.None, 3, PseudoHeaders.Skip(5).ToArray()),
                Frame(H2FrameType.Continuation, HeaderFlags.EndHeaders, 3, UserAgent),
                // Not read
                Frame(H2FrameType.Data, HeaderFlags.EndStream, 3, 1, 2, 3)));

            var request = await Http2FirstRequestReader.Read(stream, CancellationToken.None);

            Assert.Equal(3, request.StreamIdentifier);
            Assert.Equal(H2Fingerprint.Parse(FirefoxH2, new H2StreamPriority(42), 3), request.Fingerprint);
            Assert.Contains("\r\nuser-agent: probe/1.0\r\n", request.Header, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task What_Comes_Before_The_Request_And_Is_Not_Part_Of_The_Fingerprint_Is_Ignored()
        {
            var stream = new ScriptedStream(Concat(
                FirstFlight("3:100;4:65536;2:0|1048510465|3:0:0:201,5:1:3:1|m,s,a,p"),
                Frame(H2FrameType.Ping, HeaderFlags.None, 0, new byte[8]),
                // An update of the settings, then a second WINDOW_UPDATE: not what the client opened with
                Frame(H2FrameType.Settings, HeaderFlags.None, 0, 0, 4, 0, 0, 0, 1),
                Frame(H2FrameType.WindowUpdate, HeaderFlags.None, 0, 0, 0, 0, 9),
                Frame((H2FrameType) 0x42, HeaderFlags.None, 0, 1, 2, 3),
                Frame(H2FrameType.Headers, HeaderFlags.EndHeaders | HeaderFlags.EndStream, 1,
                    new byte[] { 0x82, 0x87, 0x01, 0x01, (byte) 'h', 0x84 })));

            var request = await Http2FirstRequestReader.Read(stream, CancellationToken.None);

            Assert.Equal(
                "3:100;4:65536;2:0|1048510465|3:0:0:201,5:1:3:1|m,s,a,p", request.Fingerprint!.AkamaiText);

            // Each SETTINGS frame is acknowledged
            Assert.Equal(2, Frames(stream.Written).Count(f => f.Flags == HeaderFlags.Ack));
        }

        public static TheoryData<string, byte[]> Unreadable => new() {
            { "not a preface", Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: localhost\r\n\r\n") },
            { "a preface cut short", FirstFlight().Take(10).ToArray() },
            { "no request", FirstFlight() },
            { "a frame cut short", Concat(FirstFlight(), new byte[] { 0x00, 0x00, 0x08, 0x01 }) },
            { "gone before a request", Concat(FirstFlight(), Frame(H2FrameType.Goaway, HeaderFlags.None, 0, new byte[8])) }, {
                "a header block interrupted by another frame", Concat(
                    FirstFlight(),
                    Frame(H2FrameType.Headers, HeaderFlags.None, 1, PseudoHeaders),
                    Frame(H2FrameType.Ping, HeaderFlags.None, 0, new byte[8]),
                    Frame(H2FrameType.Continuation, HeaderFlags.EndHeaders, 1, UserAgent))
            }, {
                "a header block continued on another stream", Concat(
                    FirstFlight(),
                    Frame(H2FrameType.Headers, HeaderFlags.None, 1, PseudoHeaders),
                    Frame(H2FrameType.Continuation, HeaderFlags.EndHeaders, 3, UserAgent))
            }, {
                "a padding longer than the frame", Concat(
                    FirstFlight(),
                    Frame(H2FrameType.Headers, HeaderFlags.Padded | HeaderFlags.EndHeaders, 1, 0x40, 0x82))
            }, {
                "a header block that is not one", Concat(
                    FirstFlight(),
                    Frame(H2FrameType.Headers, HeaderFlags.EndHeaders, 1, 0xbf, 0xff, 0xff, 0xff, 0xff, 0xff))
            }, {
                "a header larger than a request holds", Concat(
                    new[] { FirstFlight(), Frame(H2FrameType.Headers, HeaderFlags.None, 1, new byte[16000]) }
                        .Concat(Enumerable.Repeat(
                            Frame(H2FrameType.Continuation, HeaderFlags.None, 1, new byte[16000]), 4))
                        .ToArray())
            }, {
                "a frame larger than a client can send", Concat(
                    FirstFlight(), new byte[] { 0x00, 0x40, 0x01, 0x01, 0x04, 0x00, 0x00, 0x00, 0x01 },
                    new byte[16385])
            }
        };

        [Theory]
        [MemberData(nameof(Unreadable))]
        public async Task What_Is_Not_A_Request_Over_Http2_Is_Refused_As_A_Connection_That_Fails(string what, byte[] sent)
        {
            // The listener reports the client with its ClientHello alone on an IOException
            var exception = await Assert.ThrowsAnyAsync<IOException>(
                () => Http2FirstRequestReader.Read(new ScriptedStream(sent), CancellationToken.None));

            Assert.False(string.IsNullOrEmpty(exception.Message), what);
        }

        [Fact]
        public async Task A_Fingerprint_That_Holds_More_Than_A_Fingerprint_Can_Is_Left_Out_And_The_Request_Is_Read()
        {
            var settings = new byte[(H2Fingerprint.MaxEntryCount + 1) * 6];

            for (var i = 0; i <= H2Fingerprint.MaxEntryCount; i++) {
                BinaryPrimitives.WriteUInt16BigEndian(settings.AsSpan(i * 6), (ushort) (100 + i));
            }

            var stream = new ScriptedStream(Concat(
                H2Constants.Preface,
                Frame(H2FrameType.Settings, HeaderFlags.None, 0, settings),
                Frame(H2FrameType.Headers, HeaderFlags.EndHeaders | HeaderFlags.EndStream, 1,
                    Concat(PseudoHeaders, UserAgent))));

            var request = await Http2FirstRequestReader.Read(stream, CancellationToken.None);

            Assert.Null(request.Fingerprint);
            Assert.Contains("probe/1.0", request.Header);
        }

        [Fact]
        public async Task The_Response_Is_A_Header_Block_Its_Body_And_A_Go_Away()
        {
            var stream = new ScriptedStream(Array.Empty<byte>());
            var body = Encoding.ASCII.GetBytes(new string('a', 16384) + "b");

            await Http2FirstRequestReader.WriteTextResponse(stream, 3, body, CancellationToken.None);

            var frames = Frames(stream.Written);

            Assert.Equal(new[] {
                (H2FrameType.Headers, HeaderFlags.EndHeaders, 3),
                (H2FrameType.Data, HeaderFlags.None, 3),
                (H2FrameType.Data, HeaderFlags.EndStream, 3),
                (H2FrameType.Goaway, HeaderFlags.None, 0)
            }, frames.Select(f => (f.Type, f.Flags, f.Stream)));

            Assert.Equal(body, Concat(frames[1].Body, frames[2].Body));
            Assert.Equal(16384, frames[1].Body.Length);

            // The last stream answered, and no error
            Assert.Equal(new byte[] { 0, 0, 0, 3, 0, 0, 0, 0 }, frames[3].Body);

            // ":status: 200", then three literals named after the static table of HPACK
            var header = frames[0].Body;

            Assert.Equal(0x88, header[0]);

            Assert.Equal(
                Concat(new byte[] { 0x0f, 0x0d, 0x05 }, Encoding.ASCII.GetBytes("16385")),
                header.Skip(1 + 3 + "text/plain; charset=utf-8".Length).Take(8));
        }

        /// <summary>
        ///     A connection whose client has already sent everything it sends.
        /// </summary>
        private sealed class ScriptedStream : Stream
        {
            private readonly MemoryStream _sent;
            private readonly MemoryStream _written = new();

            public ScriptedStream(byte[] sent)
            {
                _sent = new MemoryStream(sent);
            }

            public byte[] Written => _written.ToArray();

            public override bool CanRead => true;

            public override bool CanSeek => false;

            public override bool CanWrite => true;

            public override long Length => throw new NotSupportedException();

            public override long Position {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                return _sent.Read(buffer, offset, count);
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                _written.Write(buffer, offset, count);
            }

            public override void Flush()
            {
            }

            public override long Seek(long offset, SeekOrigin origin)
            {
                throw new NotSupportedException();
            }

            public override void SetLength(long value)
            {
                throw new NotSupportedException();
            }
        }
    }
}
