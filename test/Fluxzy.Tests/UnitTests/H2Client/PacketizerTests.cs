// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using Fluxzy.Clients.H2;
using Xunit;

namespace Fluxzy.Tests.UnitTests.H2Client
{
    /// <summary>
    ///     A header block larger than a frame is sent as one HEADERS frame followed by
    ///     CONTINUATION frames. END_STREAM only exists on HEADERS (RFC 9113, 6.2 and 6.10):
    ///     the remote ignores it on CONTINUATION and the stream stays open.
    /// </summary>
    public class PacketizerTests
    {
        private const int MaxFrameSize = 16384;

        [Theory]
        [InlineData(20_000)]
        [InlineData(40_000)]
        [InlineData(MaxFrameSize - 9 + 1)]
        public void SplitBlock_EndStream_IsOnTheHeadersFrame(int blockLength)
        {
            var frames = Packetize(blockLength, endStream: true, out _);

            Assert.True(frames.Count > 1);
            Assert.Equal(H2FrameType.Headers, frames[0].Type);
            Assert.True(frames[0].Flags.HasFlag(HeaderFlags.EndStream));
            Assert.False(frames[0].Flags.HasFlag(HeaderFlags.EndHeaders));

            foreach (var continuation in frames.Skip(1)) {
                Assert.Equal(H2FrameType.Continuation, continuation.Type);
                Assert.False(continuation.Flags.HasFlag(HeaderFlags.EndStream));
            }
        }

        [Theory]
        [InlineData(20_000, true)]
        [InlineData(20_000, false)]
        [InlineData(40_000, true)]
        public void SplitBlock_EndHeaders_IsOnTheLastFrameOnly(int blockLength, bool endStream)
        {
            var frames = Packetize(blockLength, endStream, out _);

            for (var i = 0; i < frames.Count; i++) {
                Assert.Equal(i == frames.Count - 1, frames[i].Flags.HasFlag(HeaderFlags.EndHeaders));
            }
        }

        [Fact]
        public void SplitBlock_WithoutEndStream_NoFrameEndsTheStream()
        {
            var frames = Packetize(40_000, endStream: false, out _);

            Assert.All(frames, f => Assert.False(f.Flags.HasFlag(HeaderFlags.EndStream)));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void SingleFrame_CarriesBothFlags(bool endStream)
        {
            var frames = Packetize(500, endStream, out _);

            var frame = Assert.Single(frames);

            Assert.Equal(H2FrameType.Headers, frame.Type);
            Assert.True(frame.Flags.HasFlag(HeaderFlags.EndHeaders));
            Assert.Equal(endStream, frame.Flags.HasFlag(HeaderFlags.EndStream));
        }

        [Theory]
        [InlineData(500)]
        [InlineData(20_000)]
        [InlineData(40_000)]
        public void Payloads_PutTogether_AreTheBlock(int blockLength)
        {
            var frames = Packetize(blockLength, endStream: true, out var block);

            Assert.Equal(block, frames.SelectMany(f => f.Payload).ToArray());
            Assert.All(frames, f => Assert.Equal(7, f.StreamIdentifier));
            Assert.All(frames, f => Assert.True(f.Payload.Length <= MaxFrameSize));
        }

        private static List<Frame> Packetize(int blockLength, bool endStream, out byte[] block)
        {
            block = new byte[blockLength];
            new Random(9).NextBytes(block);

            var buffer = new byte[blockLength + 1024];

            var written = Packetizer.PacketizeHeader(block, buffer, endStream, 7, MaxFrameSize);

            return ReadFrames(written);
        }

        private static List<Frame> ReadFrames(ReadOnlySpan<byte> data)
        {
            var result = new List<Frame>();

            while (data.Length > 0) {
                var length = (data[0] << 16) | (data[1] << 8) | data[2];

                result.Add(new Frame(
                    (H2FrameType) data[3],
                    (HeaderFlags) data[4],
                    BinaryPrimitives.ReadInt32BigEndian(data.Slice(5, 4)) & 0x7FFFFFFF,
                    data.Slice(9, length).ToArray()));

                data = data.Slice(9 + length);
            }

            return result;
        }

        private sealed class Frame
        {
            public Frame(H2FrameType type, HeaderFlags flags, int streamIdentifier, byte[] payload)
            {
                Type = type;
                Flags = flags;
                StreamIdentifier = streamIdentifier;
                Payload = payload;
            }

            public H2FrameType Type { get; }

            public HeaderFlags Flags { get; }

            public int StreamIdentifier { get; }

            public byte[] Payload { get; }
        }
    }
}
