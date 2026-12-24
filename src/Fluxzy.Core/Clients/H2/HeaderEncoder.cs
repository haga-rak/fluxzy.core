// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers;
using System.Collections.Generic;
using Fluxzy.Clients.H2.Encoder;
using Fluxzy.Misc.ResizableBuffers;

namespace Fluxzy.Clients.H2
{
    public class HeaderEncoder : IHeaderEncoder
    {
        private readonly H2StreamSetting _streamSetting;
        private readonly H2PseudoHeaderOrder _pseudoHeaderOrder;
        private readonly H2StreamPriority? _headersPriority;

        public HeaderEncoder(
            HPackEncoder hPackEncoder,
            HPackDecoder hPackDecoder,
            H2StreamSetting streamSetting)
        {
            Encoder = hPackEncoder;
            Decoder = hPackDecoder;
            _streamSetting = streamSetting;
        }

        /// <summary>
        ///     An encoder that shapes requests as the fingerprint says: the order of the
        ///     pseudo-headers and the priority carried by HEADERS.
        /// </summary>
        public HeaderEncoder(
            HPackEncoder hPackEncoder,
            HPackDecoder hPackDecoder,
            H2StreamSetting streamSetting,
            H2Fingerprint fingerprint)
            : this(hPackEncoder, hPackDecoder, streamSetting)
        {
            _pseudoHeaderOrder = fingerprint.PseudoHeaderOrder;
            _headersPriority = fingerprint.HeadersPriority;
        }

        public HPackEncoder Encoder { get; }

        public HPackDecoder Decoder { get; }

        public ReadOnlyMemory<byte> Encode(HeaderEncodingJob encodingJob, RsBuffer destinationBuffer, bool endStream)
        {
            // heavy assumption that encoded length is at much twice larger than initial chars
            var encodedMaxLength = encodingJob.Data.Length * 2;
            byte[]? heapBuffer = null;

            try {
                var buffer = encodedMaxLength < 1024
                    ? stackalloc byte[encodedMaxLength]
                    : heapBuffer = ArrayPool<byte>.Shared.Rent(encodedMaxLength);

                var encodedHeader = Encoder.Encode(
                    encodingJob.Data, buffer, true, _pseudoHeaderOrder, encodingJob.EncodingProfile);

                // Each frame adds a 9-byte header. Ensure the destination buffer
                // is large enough for the HPACK data plus all frame headers.
                var maxFrameSize = _streamSetting.Remote.MaxFrameSize;
                var payloadLength = encodedHeader.Length + Packetizer.PriorityLength;
                var frameCount = (payloadLength / (maxFrameSize - 9)) + 1;
                var requiredSize = payloadLength + (frameCount * 9);
                destinationBuffer.Ensure(requiredSize);

                var res = Packetizer.PacketizeHeader(
                    encodedHeader, destinationBuffer.Buffer,
                    endStream, encodingJob.StreamIdentifier,
                    maxFrameSize, encodingJob.StreamDependency, _headersPriority);

                return destinationBuffer.Memory.Slice(0, res.Length);
            }
            finally {
                if (heapBuffer != null)
                    ArrayPool<byte>.Shared.Return(heapBuffer);
            }
        }

        public ReadOnlyMemory<char> Decode(ReadOnlyMemory<byte> encodedBuffer, Memory<char> destinationBuffer)
        {
            var res = Decoder.Decode(encodedBuffer.Span, destinationBuffer.Span);

            return destinationBuffer.Slice(0, res.Length);
        }

        /// <summary>
        ///     Encode trailer fields and packetize as HEADERS frame(s) with EndStream.
        /// </summary>
        public ReadOnlyMemory<byte> EncodeTrailers(
            IList<HeaderField> trailers, RsBuffer destinationBuffer, int streamIdentifier)
        {
            var encodedMaxLength = 0;

            foreach (var t in trailers) {
                encodedMaxLength += (t.Name.Length + t.Value.Length + 64) * 2;
            }

            if (encodedMaxLength == 0)
                encodedMaxLength = 64;

            byte[]? heapBuffer = null;

            try {
                var buffer = encodedMaxLength < 1024
                    ? stackalloc byte[encodedMaxLength]
                    : heapBuffer = ArrayPool<byte>.Shared.Rent(encodedMaxLength);

                var encodedHeader = Encoder.EncodeFields(trailers, buffer);

                var res = Packetizer.PacketizeHeader(
                    encodedHeader, destinationBuffer.Buffer,
                    true, streamIdentifier,
                    _streamSetting.Remote.MaxFrameSize, 0);

                return destinationBuffer.Memory.Slice(0, res.Length);
            }
            finally {
                if (heapBuffer != null)
                    ArrayPool<byte>.Shared.Return(heapBuffer);
            }
        }
    }
}
