// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Clients;
using Fluxzy.Clients.H11;
using Xunit;

namespace Fluxzy.Tests.UnitTests.Websockets
{
    /// <summary>
    ///     What a <see cref="WebSocketStream" /> reads is kept in segments of a few KB until it is
    ///     captured, and a frame header may start in a segment and end in the next one. With
    ///     thousands of frames whose length does not divide the segment size, headers are split
    ///     at every possible position.
    /// </summary>
    public class WebSocketStreamSplitHeaderTests
    {
        private const uint Mask = 0xA1B2C3D4;

        [Theory]
        [CombinatorialData]
        public async Task Frames_Are_Captured_When_Their_Header_Is_Split(
            [CombinatorialValues(125, 501, 502, 503)] int payloadLength, bool masked)
        {
            const int frameCount = 6000;

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(TimeoutConstants.Short));
            var expected = BuildPayload(payloadLength);
            var input = new MemoryStream(BuildFrames(frameCount, expected, masked));
            var captured = new List<WsMessage>();

            await using (var stream = new WebSocketStream(input, ITimingProvider.Default, CancellationToken.None,
                             captured.Add,
                             _ => throw new InvalidOperationException("Small messages are kept in memory"))) {
                await stream.CopyToAsync(Stream.Null, cts.Token);
            }

            Assert.Equal(frameCount, captured.Count);

            Assert.All(captured, message => {
                Assert.Equal(WsOpCode.Binary, message.OpCode);
                Assert.Equal(payloadLength, message.Length);
                Assert.Equal(expected, message.Data);
            });
        }

        private static byte[] BuildPayload(int length)
        {
            var payload = new byte[length];

            new Random(9).NextBytes(payload);

            return payload;
        }

        /// <summary>
        ///     Binary frames, one per message
        /// </summary>
        private static byte[] BuildFrames(int count, byte[] payload, bool masked)
        {
            var extendedLength = payload.Length >= 126;
            var headerLength = 2 + (extendedLength ? 2 : 0) + (masked ? 4 : 0);
            var frame = new byte[headerLength + payload.Length];
            var index = 0;

            frame[index++] = 0x82;

            if (extendedLength) {
                frame[index++] = (byte) (126 | (masked ? 0x80 : 0));
                BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(index), (ushort) payload.Length);
                index += 2;
            }
            else {
                frame[index++] = (byte) (payload.Length | (masked ? 0x80 : 0));
            }

            Span<byte> maskBytes = stackalloc byte[4];

            if (masked) {
                BinaryPrimitives.WriteUInt32BigEndian(maskBytes, Mask);
                maskBytes.CopyTo(frame.AsSpan(index));
                index += 4;
            }

            for (var i = 0; i < payload.Length; i++) {
                frame[index + i] = (byte) (payload[i] ^ (masked ? maskBytes[i % 4] : 0));
            }

            var frames = new byte[count * frame.Length];

            for (var i = 0; i < count; i++) {
                frame.CopyTo(frames, i * frame.Length);
            }

            return frames;
        }
    }
}
