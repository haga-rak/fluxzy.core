// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using Fluxzy.Clients.H2.Frames;

namespace Fluxzy.Clients.H2
{
    public class Packetizer
    {
        /// <summary>
        ///     Writes a header block as one HEADERS frame, followed by CONTINUATION frames when
        ///     the block does not fit in one frame. END_STREAM goes on the HEADERS frame, the only
        ///     one of the two that has it; END_HEADERS goes on the last frame.
        /// </summary>
        /// <param name="rawData">The encoded header block</param>
        /// <param name="buffer">Where the frames are written</param>
        /// <param name="endStream">True when no DATA frame follows on this stream</param>
        /// <param name="streamIdentifier"></param>
        /// <param name="maxFrameSize"></param>
        /// <param name="streamDependency"></param>
        /// <returns>The written part of <paramref name="buffer" /></returns>
        public static ReadOnlySpan<byte> PacketizeHeader(
            ReadOnlySpan<byte> rawData,
            Span<byte> buffer, bool endStream, int streamIdentifier,
            int maxFrameSize, int streamDependency = 0)
        {
            var currentWritten = 0;
            var remains = rawData.Length;
            var maxPayload = maxFrameSize - 9;
            var first = true;

            while (remains > 0) {
                var writableLength = Math.Min(maxPayload, remains);

                var end = writableLength == remains;

                // END_STREAM is not defined on CONTINUATION: the peer ignores it there and
                // the stream stays open.
                var frameEndStream = endStream && first;

                var frame = H2Frame.BuildHeaderFrameHeader(writableLength, streamIdentifier, first, frameEndStream,
                    end);

                frame.Write(buffer.Slice(currentWritten));

                currentWritten += 9;

                var headerFrame = new HeadersFrame(false, 0, false, end, frameEndStream, 0, false, streamDependency);

                var body = rawData.Slice(rawData.Length - remains, writableLength);

                currentWritten += headerFrame.Write(buffer.Slice(currentWritten), body);

                first = false;

                remains -= writableLength;
            }

            return buffer.Slice(0, currentWritten);
        }
    }
}
