// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers.Binary;
using Fluxzy.Misc;

namespace Fluxzy.Clients.H2.Frames
{
    public readonly ref struct PriorityFrame
    {
        public PriorityFrame(ReadOnlySpan<byte> data, int streamIdentifier)
        {
            StreamIdentifier = streamIdentifier;
            Exclusive = data[0] >> 7 == 1;
            StreamDependency = BinaryPrimitives.ReadInt32BigEndian(data) & 0x7FFFFFFF;
            Weight = data[4];
        }

        /// <param name="weight">The value the frame holds: the weight of the stream minus one</param>
        public PriorityFrame(int streamIdentifier, bool exclusive, int streamDependency, byte weight)
        {
            StreamIdentifier = streamIdentifier;
            Exclusive = exclusive;
            StreamDependency = streamDependency;
            Weight = weight;
        }

        public int StreamIdentifier { get; }

        public bool Exclusive { get; }

        public int StreamDependency { get; }

        public byte Weight { get; }

        public int BodyLength => 5;

        public int Write(Span<byte> buffer)
        {
            var offset =
                H2Frame.Write(buffer, BodyLength, H2FrameType.Priority, HeaderFlags.None, StreamIdentifier);

            buffer = buffer.Slice(offset).BuWrite_1_31(Exclusive, StreamDependency);
            buffer = buffer.BuWrite_8(Weight);

            return 9 + 5;
        }
    }
}
