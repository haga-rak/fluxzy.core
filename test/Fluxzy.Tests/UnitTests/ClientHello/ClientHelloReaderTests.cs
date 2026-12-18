// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Core.ClientHello;
using Xunit;
using static Fluxzy.Tests.UnitTests.ClientHello.ClientHelloBytes;

namespace Fluxzy.Tests.UnitTests.ClientHello
{
    public class ClientHelloReaderTests
    {
        private const ClientHelloParts Everything = ClientHelloParts.ServerName | ClientHelloParts.Fingerprint;

        private static readonly TimeSpan ShortWait = TimeSpan.FromMilliseconds(150);

        // Fails a test that would otherwise hang on a read that should not have been made.
        private static readonly TimeSpan Guard = TimeSpan.FromSeconds(20);

        private static readonly byte[] SampleHello = Record(Hello(
            ServerName("example.com"), SupportedGroups(0x001D, 0x0017), Alpn("h2", "http/1.1")));

        private readonly ClientHelloFingerprintCache _cache = new();

        private async Task<ClientHelloReadResult> Read(
            Stream stream, ClientHelloParts parts = Everything, TimeSpan? maxWait = null,
            CancellationToken token = default)
        {
            return await new ClientHelloReader(_cache).ReadAsync(stream, parts, maxWait, token).AsTask().WaitAsync(Guard);
        }

        /// <summary>
        ///     Reads what the stream gives back until <paramref name="length" /> bytes are there.
        /// </summary>
        private static async Task<byte[]> ReplayAsync(Stream stream, int length)
        {
            var result = new byte[length];
            var offset = 0;

            while (offset < length) {
                var read = await stream.ReadAsync(result.AsMemory(offset)).AsTask().WaitAsync(Guard);

                if (read == 0)
                    break;

                offset += read;
            }

            return result.AsSpan(0, offset).ToArray();
        }

        [Fact]
        public async Task ClientHello_Is_Read_Parsed_And_Given_Back()
        {
            var result = await Read(new MemoryStream(SampleHello));

            Assert.True(result.HasData);
            Assert.True(result.IsTlsHandshake);
            Assert.Equal(ClientHelloParseStatus.Success, result.Status);
            Assert.Equal("example.com", result.ServerName);
            Assert.NotNull(result.Fingerprint);
            Assert.Equal(new[] { "h2", "http/1.1" }, result.Fingerprint.AlpnProtocols);
            Assert.Equal(SampleHello, await ReplayAsync(result.Stream, SampleHello.Length + 1));
        }

        [Fact]
        public async Task Nothing_Is_Extracted_Unless_Asked()
        {
            var result = await Read(new MemoryStream(SampleHello), ClientHelloParts.None);

            Assert.Equal(ClientHelloParseStatus.Success, result.Status);
            Assert.Null(result.ServerName);
            Assert.Null(result.Fingerprint);
            Assert.Equal(0, _cache.Count);
        }

        [Fact]
        public async Task Server_Name_Alone_Does_Not_Touch_The_Cache()
        {
            var result = await Read(new MemoryStream(SampleHello), ClientHelloParts.ServerName);

            Assert.Equal("example.com", result.ServerName);
            Assert.Null(result.Fingerprint);
            Assert.Equal(0, _cache.Count);
        }

        [Fact]
        public async Task Fingerprint_Alone_Leaves_The_Server_Name_Out()
        {
            var result = await Read(new MemoryStream(SampleHello), ClientHelloParts.Fingerprint);

            Assert.Null(result.ServerName);
            Assert.NotNull(result.Fingerprint);
        }

        [Fact]
        public async Task Two_Connections_Of_The_Same_Client_Share_One_Fingerprint()
        {
            var first = await Read(new MemoryStream(Record(Hello(ServerName("a.example.com"), Alpn("h2")))));
            var second = await Read(new MemoryStream(Record(Hello(ServerName("b.example.org"), Alpn("h2")))));

            Assert.NotNull(first.Fingerprint);
            Assert.Same(first.Fingerprint, second.Fingerprint);
            Assert.Equal("a.example.com", first.ServerName);
            Assert.Equal("b.example.org", second.ServerName);
        }

        [Fact]
        public async Task Hello_Without_Server_Name_Gives_None()
        {
            var result = await Read(new MemoryStream(Record(Hello(Alpn("h2")))));

            Assert.Equal(ClientHelloParseStatus.Success, result.Status);
            Assert.Null(result.ServerName);
            Assert.NotNull(result.Fingerprint);
        }

        [Fact]
        public async Task Empty_Stream_Reports_No_Data_And_Keeps_The_Original_Stream()
        {
            var stream = new MemoryStream();
            var result = await Read(stream);

            Assert.False(result.HasData);
            Assert.False(result.IsTlsHandshake);
            Assert.Same(stream, result.Stream);
            Assert.Null(result.Fingerprint);
        }

        [Fact]
        public async Task Other_Protocol_Is_Detected_On_The_First_Read_And_Given_Back()
        {
            var request = Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: example.com\r\n\r\n");
            var stream = new ScriptedStream(ScriptedStreamEnd.Silence, request);

            var result = await Read(stream);

            Assert.True(result.HasData);
            Assert.False(result.IsTlsHandshake);
            Assert.Equal(ClientHelloParseStatus.NotClientHello, result.Status);
            Assert.Null(result.Fingerprint);
            Assert.Equal(0, stream.ReadsPastTheScript);
            Assert.Equal(request, await ReplayAsync(result.Stream, request.Length));
        }

        [Fact]
        public async Task Other_Protocol_Is_Detected_On_Its_First_Byte()
        {
            var stream = ScriptedStream.InChunksOf(1, Encoding.ASCII.GetBytes("GET /"), ScriptedStreamEnd.Silence);

            var result = await Read(stream);

            Assert.False(result.IsTlsHandshake);
            Assert.Equal(new[] { (byte) 'G' }, await ReplayAsync(result.Stream, 1));
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(5)]
        [InlineData(7)]
        [InlineData(64)]
        public async Task ClientHello_Delivered_In_Pieces_Is_Read(int chunkLength)
        {
            var stream = ScriptedStream.InChunksOf(chunkLength, SampleHello, ScriptedStreamEnd.Silence);

            var result = await Read(stream);

            Assert.Equal(ClientHelloParseStatus.Success, result.Status);
            Assert.Equal("example.com", result.ServerName);
            Assert.Equal(SampleHello, await ReplayAsync(result.Stream, SampleHello.Length));
        }

        [Fact]
        public async Task Reader_Does_Not_Wait_For_More_Than_The_ClientHello()
        {
            // After its ClientHello a client waits for the server: a read past it would hang.
            var stream = new ScriptedStream(ScriptedStreamEnd.Silence, SampleHello);

            var result = await Read(stream);

            Assert.Equal(ClientHelloParseStatus.Success, result.Status);
            Assert.Equal(0, stream.ReadsPastTheScript);
        }

        [Theory]
        [MemberData(nameof(ClientHelloCapturesTests.AllCaptures), MemberType = typeof(ClientHelloCapturesTests))]
        public async Task Capture_Cut_In_Two_At_Any_Offset_Is_Read(string name)
        {
            var capture = ClientHelloCapturesTests.ReadCapture(name);
            var expected = ClientHelloCapturesTests.Fingerprint(capture)!.Ja3;
            var reader = new ClientHelloReader(_cache);

            for (var cut = 1; cut < capture.Length; cut++) {
                var stream = new ScriptedStream(ScriptedStreamEnd.Silence,
                    capture.AsSpan(0, cut).ToArray(), capture.AsSpan(cut).ToArray());

                var result = await reader.ReadAsync(stream, Everything, null, default);

                Assert.Equal(ClientHelloParseStatus.Success, result.Status);
                Assert.NotNull(result.ServerName);
                Assert.Equal(expected, result.Fingerprint!.Ja3);
                Assert.Equal(0, stream.ReadsPastTheScript);
                Assert.Equal(capture, await ReplayAsync(result.Stream, capture.Length));

                await result.Stream.DisposeAsync();
            }

            Assert.Equal(1, _cache.Count);
        }

        [Theory]
        [InlineData(new[] { 1 })]
        [InlineData(new[] { 4 })]
        [InlineData(new[] { 10, 10, 10 })]
        public async Task ClientHello_Spread_Over_Several_Records_Is_Read(int[] payloadSizes)
        {
            var handshake = Hello(ServerName("example.com"), Alpn("h2"));
            var records = Records(handshake, payloadSizes);
            var stream = ScriptedStream.InChunksOf(3, records, ScriptedStreamEnd.Silence);

            var result = await Read(stream);

            Assert.Equal(ClientHelloParseStatus.Success, result.Status);
            Assert.Equal("example.com", result.ServerName);
            Assert.Equal(TlsClientHelloFingerprintTests.Create(handshake).Ja3, result.Fingerprint!.Ja3);
            Assert.Equal(records, await ReplayAsync(result.Stream, records.Length));
        }

        [Fact]
        public async Task ClientHello_Larger_Than_The_Initial_Buffer_Is_Read()
        {
            var records = Record(Hello(ServerName("example.com"), Extension(TlsExtensionTypes.Padding, new byte[9000])));
            var stream = ScriptedStream.InChunksOf(1000, records, ScriptedStreamEnd.Silence);

            var result = await Read(stream);

            Assert.Equal(ClientHelloParseStatus.Success, result.Status);
            Assert.Equal("example.com", result.ServerName);
            Assert.Equal(records, await ReplayAsync(result.Stream, records.Length));
        }

        [Fact]
        public async Task ClientHello_At_The_Largest_Record_Size_Is_Read()
        {
            var baseLength = Hello(Extension(TlsExtensionTypes.Padding)).Length;
            var records = Record(Hello(Extension(TlsExtensionTypes.Padding,
                new byte[ClientHelloFraming.MaxRecordPayloadLength - baseLength])));

            var result = await Read(new ScriptedStream(ScriptedStreamEnd.Silence, records));

            Assert.Equal(ClientHelloParseStatus.Success, result.Status);
            Assert.Equal(records, await ReplayAsync(result.Stream, records.Length));
        }

        [Fact]
        public async Task Bytes_Received_Along_With_The_ClientHello_Are_Given_Back_Too()
        {
            var earlyData = new byte[] { 0x17, 0x03, 0x03, 0x00, 0x02, 0xAA, 0xBB };
            var all = Concat(SampleHello, earlyData);

            var result = await Read(new ScriptedStream(ScriptedStreamEnd.Silence, all));

            Assert.Equal(ClientHelloParseStatus.Success, result.Status);
            Assert.Equal(all, await ReplayAsync(result.Stream, all.Length));
        }

        [Fact]
        public async Task Data_Sent_After_The_Read_Flows_Through_The_Returned_Stream()
        {
            var later = new byte[] { 0x14, 0x03, 0x03, 0x00, 0x01, 0x01 };
            var stream = new ScriptedStream(ScriptedStreamEnd.EndOfStream, SampleHello, later);

            var result = await Read(stream);

            Assert.Equal(Concat(SampleHello, later), await ReplayAsync(result.Stream, SampleHello.Length + later.Length + 1));
        }

        [Fact]
        public async Task Writes_On_The_Returned_Stream_Reach_The_Client()
        {
            var stream = new ScriptedStream(ScriptedStreamEnd.Silence, SampleHello);
            var result = await Read(stream);

            await result.Stream.WriteAsync(new byte[] { 1, 2, 3 });

            Assert.Equal(new byte[] { 1, 2, 3 }, stream.Written.ToArray());
        }

        [Fact]
        public async Task Client_Closing_Inside_Its_ClientHello_Gives_Back_What_Was_Read()
        {
            var truncated = SampleHello.AsSpan(0, 15).ToArray();

            var result = await Read(new MemoryStream(truncated));

            Assert.True(result.HasData);
            Assert.True(result.IsTlsHandshake);
            Assert.Equal(ClientHelloParseStatus.Incomplete, result.Status);
            Assert.Null(result.ServerName);
            Assert.Null(result.Fingerprint);
            Assert.Equal(truncated, await ReplayAsync(result.Stream, truncated.Length + 1));
        }

        [Fact]
        public async Task Malformed_ClientHello_Is_Given_Back_Without_Fingerprint()
        {
            var records = Record(Hello(ServerName("example.com"), Extension(TlsExtensionTypes.SupportedGroups)));

            var result = await Read(new ScriptedStream(ScriptedStreamEnd.Silence, records));

            Assert.True(result.IsTlsHandshake);
            Assert.Equal(ClientHelloParseStatus.Malformed, result.Status);
            Assert.Null(result.ServerName);
            Assert.Null(result.Fingerprint);
            Assert.Equal(records, await ReplayAsync(result.Stream, records.Length));
        }

        [Fact]
        public async Task Record_That_Is_Not_A_ClientHello_Stops_The_Read_At_Once()
        {
            // A ServerHello header, announcing far more than what is sent.
            var data = new byte[] { 0x16, 0x03, 0x03, 0x40, 0x00, 0x02 };
            var stream = new ScriptedStream(ScriptedStreamEnd.Silence, data);

            var result = await Read(stream);

            Assert.True(result.IsTlsHandshake);
            Assert.Equal(ClientHelloParseStatus.NotClientHello, result.Status);
            Assert.Equal(0, stream.ReadsPastTheScript);
            Assert.Equal(data, await ReplayAsync(result.Stream, data.Length));
        }

        // ----- Bounded wait -----

        [Fact]
        public async Task Silent_Client_Is_Released_After_The_Wait_With_The_Original_Stream()
        {
            var stream = new ScriptedStream(ScriptedStreamEnd.Silence);
            var watch = Stopwatch.StartNew();

            var result = await Read(stream, maxWait: ShortWait);

            Assert.InRange(watch.Elapsed, ShortWait - TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(10));
            Assert.False(result.HasData);
            Assert.Same(stream, result.Stream);
        }

        [Fact]
        public async Task Client_Stalling_Inside_Its_ClientHello_Is_Released_With_What_Was_Read()
        {
            var partial = SampleHello.AsSpan(0, 20).ToArray();

            var result = await Read(new ScriptedStream(ScriptedStreamEnd.Silence, partial), maxWait: ShortWait);

            Assert.True(result.HasData);
            Assert.True(result.IsTlsHandshake);
            Assert.Equal(ClientHelloParseStatus.Incomplete, result.Status);
            Assert.Equal(partial, await ReplayAsync(result.Stream, partial.Length));
        }

        [Fact]
        public async Task Bounded_Wait_Does_Not_Delay_A_Client_That_Sends_Its_ClientHello()
        {
            var watch = Stopwatch.StartNew();

            var result = await Read(new ScriptedStream(ScriptedStreamEnd.Silence, SampleHello),
                maxWait: TimeSpan.FromSeconds(15));

            Assert.Equal(ClientHelloParseStatus.Success, result.Status);
            Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));
        }

        [Fact]
        public async Task Error_During_A_Bounded_Wait_Ends_The_Read_Quietly()
        {
            var partial = SampleHello.AsSpan(0, 20).ToArray();

            var result = await Read(new ScriptedStream(ScriptedStreamEnd.Error, partial), maxWait: ShortWait);

            Assert.Equal(ClientHelloParseStatus.Incomplete, result.Status);
            Assert.Equal(partial, await ReplayAsync(result.Stream, partial.Length));
        }

        [Fact]
        public async Task Cancellation_During_A_Bounded_Wait_Ends_The_Read_Quietly()
        {
            var result = await Read(new MemoryStream(SampleHello), maxWait: ShortWait, token: new CancellationToken(true));

            Assert.False(result.HasData);
            Assert.Null(result.ServerName);
        }

        // ----- Unbounded wait -----

        [Fact]
        public async Task Error_Surfaces_When_The_Wait_Is_Not_Bounded()
        {
            var partial = SampleHello.AsSpan(0, 20).ToArray();

            await Assert.ThrowsAsync<IOException>(() => Read(new ScriptedStream(ScriptedStreamEnd.Error, partial)));
        }

        [Fact]
        public async Task Cancellation_Surfaces_When_The_Wait_Is_Not_Bounded()
        {
            using var source = new CancellationTokenSource(ShortWait);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => Read(new ScriptedStream(ScriptedStreamEnd.Silence), token: source.Token));
        }
    }
}
