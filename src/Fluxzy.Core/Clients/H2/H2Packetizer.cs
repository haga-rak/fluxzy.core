// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using Fluxzy.Clients.H2.Frames;
using Fluxzy.Misc;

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
            return PacketizeHeader(rawData, buffer, endStream, streamIdentifier, maxFrameSize, streamDependency, null);
        }

        /// <summary>
        ///     Length of the priority fields a HEADERS frame holds before the header block.
        /// </summary>
        internal const int PriorityLength = 5;

        /// <param name="priority">
        ///     When set, the HEADERS frame carries this priority. CONTINUATION frames never do.
        /// </param>
        internal static ReadOnlySpan<byte> PacketizeHeader(
            ReadOnlySpan<byte> rawData,
            Span<byte> buffer, bool endStream, int streamIdentifier,
            int maxFrameSize, int streamDependency, H2StreamPriority? priority)
        {
            var currentWritten = 0;
            var remains = rawData.Length;
            var maxPayload = maxFrameSize - 9;
            var first = true;

            while (remains > 0) {
                var priorityLength = first && priority.HasValue ? PriorityLength : 0;
                var writableLength = Math.Min(maxPayload - priorityLength, remains);

                var end = writableLength == remains;

                // END_STREAM is not defined on CONTINUATION: the peer ignores it there and
                // the stream stays open.
                var frameEndStream = endStream && first;

                var frame = H2Frame.BuildHeaderFrameHeader(
                    writableLength + priorityLength, streamIdentifier, first, frameEndStream,
                    end, priorityLength > 0);

                frame.Write(buffer.Slice(currentWritten));

                currentWritten += 9;

                if (priorityLength > 0) {
                    var value = priority!.Value;

                    buffer.Slice(currentWritten)
                          .BuWrite_1_31(value.Exclusive, value.StreamDependency)
                          .BuWrite_8((byte) (value.Weight - 1));

                    currentWritten += priorityLength;
                }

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
