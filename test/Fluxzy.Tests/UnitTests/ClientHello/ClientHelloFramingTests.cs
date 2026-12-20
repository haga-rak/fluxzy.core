// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Linq;
using Fluxzy.Core.ClientHello;
using Xunit;
using static Fluxzy.Tests.UnitTests.ClientHello.ClientHelloBytes;

namespace Fluxzy.Tests.UnitTests.ClientHello
{
    public class ClientHelloFramingTests
    {
        private static readonly byte[] SampleHello = Hello(
            ServerName("example.com"), SupportedGroups(0x001D, 0x0017), Alpn("h2", "http/1.1"));

        private static (ClientHelloParseStatus Status, ClientHelloFrame Frame) Inspect(ReadOnlySpan<byte> data)
        {
            var status = ClientHelloFraming.Inspect(data, out var frame);

            return (status, frame);
        }

        private static byte[]? GetHandshake(byte[] data, ClientHelloFrame frame, int? scratchLength = null)
        {
            var scratch = new byte[scratchLength ?? frame.HandshakeLength];

            return ClientHelloFraming.TryGetHandshake(data, frame, scratch, out var handshake)
                ? handshake.ToArray()
                : null;
        }

        [Fact]
        public void Single_Record_Is_Located()
        {
            var data = Record(SampleHello);
            var (status, frame) = Inspect(data);

            Assert.Equal(ClientHelloParseStatus.Success, status);
            Assert.Equal(data.Length, frame.RawLength);
            Assert.Equal(SampleHello.Length, frame.HandshakeLength);
            Assert.Equal(1, frame.RecordCount);
            Assert.Equal(SampleHello, GetHandshake(data, frame));
        }

        [Fact]
        public void Single_Record_Needs_No_Scratch()
        {
            var data = Record(SampleHello);
            var (_, frame) = Inspect(data);

            Assert.Equal(SampleHello, GetHandshake(data, frame, 0));
        }

        [Fact]
        public void Bytes_After_The_ClientHello_Are_Left_Out()
        {
            var data = Concat(Record(SampleHello), new byte[] { 0x17, 0x03, 0x03, 0x00, 0x01, 0xFF });
            var (status, frame) = Inspect(data);

            Assert.Equal(ClientHelloParseStatus.Success, status);
            Assert.Equal(data.Length - 6, frame.RawLength);
        }

        [Fact]
        public void Every_Prefix_Is_Incomplete_And_Asks_For_More_Without_Overshooting()
        {
            var data = Records(SampleHello, 10, 30);

            for (var length = 0; length < data.Length; length++) {
                var (status, frame) = Inspect(data.AsSpan(0, length));

                Assert.Equal(ClientHelloParseStatus.Incomplete, status);
                Assert.True(frame.RequiredLength > length, $"prefix {length} asks for {frame.RequiredLength}");
                Assert.True(frame.RequiredLength <= data.Length, $"prefix {length} asks for {frame.RequiredLength}");
            }
        }

        [Fact]
        public void Following_Required_Length_Reaches_The_ClientHello()
        {
            var data = Records(SampleHello, 1, 2, 20);
            var length = 0;
            var steps = 0;

            while (true) {
                var (status, frame) = Inspect(data.AsSpan(0, length));

                if (status == ClientHelloParseStatus.Success) {
                    Assert.Equal(data.Length, frame.RawLength);

                    break;
                }

                Assert.Equal(ClientHelloParseStatus.Incomplete, status);
                length = frame.RequiredLength;
                Assert.True(++steps < 16);
            }
        }

        [Theory]
        [InlineData(new[] { 1 })]             // one byte of handshake header, then the rest
        [InlineData(new[] { 3 })]             // header cut before its last byte
        [InlineData(new[] { 4 })]             // header alone
        [InlineData(new[] { 1, 1, 1, 1 })]    // header spread over four records
        [InlineData(new[] { 20, 20, 20 })]
        public void ClientHello_Spread_Over_Several_Records_Is_Joined(int[] payloadSizes)
        {
            var data = Records(SampleHello, payloadSizes);
            var (status, frame) = Inspect(data);

            Assert.Equal(ClientHelloParseStatus.Success, status);
            Assert.Equal(payloadSizes.Length + 1, frame.RecordCount);
            Assert.Equal(data.Length, frame.RawLength);
            Assert.Equal(SampleHello.Length, frame.HandshakeLength);
            Assert.Equal(SampleHello, GetHandshake(data, frame));
        }

        [Fact]
        public void Joining_Several_Records_Fails_Without_Enough_Scratch()
        {
            var data = Records(SampleHello, 20);
            var (_, frame) = Inspect(data);

            Assert.Null(GetHandshake(data, frame, frame.HandshakeLength - 1));
        }

        [Fact]
        public void Handshake_Bytes_After_The_ClientHello_In_The_Last_Record_Are_Left_Out()
        {
            var data = Concat(Record(SampleHello.AsSpan(0, 20).ToArray()),
                Record(Concat(SampleHello.AsSpan(20).ToArray(), new byte[] { 0x01, 0x02, 0x03 })));

            var (status, frame) = Inspect(data);

            Assert.Equal(ClientHelloParseStatus.Success, status);
            Assert.Equal(SampleHello, GetHandshake(data, frame));
        }

        [Theory]
        [InlineData(0x17)] // application data
        [InlineData(0x15)] // alert
        [InlineData(0x47)] // 'G' of an HTTP request
        [InlineData(0x80)] // SSLv2 hello
        public void Other_First_Byte_Is_Not_A_ClientHello(byte contentType)
        {
            Assert.Equal(ClientHelloParseStatus.NotClientHello, Inspect(new[] { contentType }).Status);
            Assert.Equal(ClientHelloParseStatus.NotClientHello, Inspect(Record(SampleHello, contentType)).Status);
        }

        [Fact]
        public void Other_Major_Version_Is_Not_A_ClientHello()
        {
            Assert.Equal(ClientHelloParseStatus.NotClientHello, Inspect(new byte[] { 0x16, 0x02 }).Status);
            Assert.Equal(ClientHelloParseStatus.NotClientHello, Inspect(Record(SampleHello, major: 0x04)).Status);
        }

        [Theory]
        [InlineData(0x00)]
        [InlineData(0x01)]
        [InlineData(0x03)]
        [InlineData(0x04)]
        public void Any_Minor_Version_Is_Accepted(byte minor)
        {
            Assert.Equal(ClientHelloParseStatus.Success, Inspect(Record(SampleHello, minor: minor)).Status);
        }

        [Fact]
        public void Other_Handshake_Type_Is_Rejected_On_Its_First_Byte()
        {
            // Record header and a single payload byte: a ServerHello.
            var data = new byte[] { 0x16, 0x03, 0x03, 0x00, 0x40, 0x02 };

            Assert.Equal(ClientHelloParseStatus.NotClientHello, Inspect(data).Status);
        }

        [Fact]
        public void Empty_Record_Is_Malformed()
        {
            Assert.Equal(ClientHelloParseStatus.Malformed, Inspect(new byte[] { 0x16, 0x03, 0x01, 0x00, 0x00 }).Status);
        }

        [Fact]
        public void Record_Larger_Than_Allowed_Is_Malformed()
        {
            var header = Concat(new byte[] { 0x16, 0x03, 0x01 }, UInt16(ClientHelloFraming.MaxRecordPayloadLength + 1));

            Assert.Equal(ClientHelloParseStatus.Malformed, Inspect(header).Status);
        }

        [Fact]
        public void Record_At_Largest_Size_Is_Accepted()
        {
            var baseLength = Hello(Extension(0xAAAA)).Length;
            var hello = Hello(Extension(0xAAAA, new byte[ClientHelloFraming.MaxRecordPayloadLength - baseLength]));
            var (status, frame) = Inspect(Record(hello));

            Assert.Equal(ClientHelloFraming.MaxRecordPayloadLength, hello.Length);
            Assert.Equal(ClientHelloParseStatus.Success, status);
            Assert.Equal(1, frame.RecordCount);
        }

        [Fact]
        public void Following_Record_Of_Another_Type_Is_Malformed()
        {
            var data = Concat(Record(SampleHello.AsSpan(0, 20).ToArray()),
                Record(SampleHello.AsSpan(20).ToArray(), 0x17));

            Assert.Equal(ClientHelloParseStatus.Malformed, Inspect(data).Status);

            // Known as soon as the first byte of the second record is there.
            Assert.Equal(ClientHelloParseStatus.Malformed, Inspect(data.AsSpan(0, 5 + 20 + 1)).Status);
        }

        [Fact]
        public void Handshake_Larger_Than_Limit_Is_Too_Large_From_Its_Header()
        {
            var handshakeHeader = Concat(new byte[] { 0x01 }, UInt24(ClientHelloParser.MaxBodyLength + 1));
            var data = Concat(new byte[] { 0x16, 0x03, 0x01 }, UInt16(4000), handshakeHeader);

            Assert.Equal(ClientHelloParseStatus.TooLarge, Inspect(data).Status);
        }

        [Fact]
        public void Too_Many_Small_Records_Are_Too_Large()
        {
            // A legal handshake length, delivered one byte per record: the record headers alone
            // exceed what the search accepts to read.
            var hello = Hello(Extension(0xAAAA, new byte[8000]));
            var data = Concat(hello.Select(b => Record(new[] { b })).ToArray());

            Assert.True(data.Length > ClientHelloFraming.MaxRawLength);
            Assert.Equal(ClientHelloParseStatus.TooLarge, Inspect(data).Status);
        }

        [Fact]
        public void Default_Frame_Gives_No_Handshake()
        {
            Assert.Null(GetHandshake(Record(SampleHello), default, 64));
        }

        [Fact]
        public void Frame_Longer_Than_Data_Gives_No_Handshake()
        {
            var data = Record(SampleHello);
            var (_, frame) = Inspect(data);

            Assert.Null(GetHandshake(data.AsSpan(0, data.Length - 1).ToArray(), frame));
        }
    }
}
