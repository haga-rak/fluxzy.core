// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers;
using System.Collections.Generic;
using Fluxzy.Clients.H2.Encoder.HPack;
using Fluxzy.Clients.H2.Encoder.Utils;

namespace Fluxzy.Clients.H2.Encoder
{
    public class HPackEncoder : IDisposable
    {
        private readonly CodecSetting _codecSetting;
        private readonly PrimitiveOperation _primitiveOperation;

        /// <summary>
        ///     Decoding process
        /// </summary>
        /// <param name="encodingContext"></param>
        /// <param name="primitiveOperation"></param>
        /// <param name="codecSetting"></param>
        /// <param name="parser"></param>
        /// <exception cref="HPackCodecException"></exception>
        /// <exception cref="ArgumentOutOfRangeException"></exception>
        internal HPackEncoder(
            EncodingContext encodingContext,
            CodecSetting? codecSetting = null,
            PrimitiveOperation? primitiveOperation = null)
        {
            Context = encodingContext;
            _primitiveOperation = primitiveOperation ?? new PrimitiveOperation(new HuffmanCodec());
            _codecSetting = codecSetting ?? new CodecSetting();
        }

        public EncodingContext Context { get; }

        public void Dispose()
        {
        }

        public ReadOnlySpan<byte> Encode(ReadOnlyMemory<char> headerContent, Span<byte> buffer, bool isHttps = true)
        {
            return Encode(headerContent, buffer, isHttps, default);
        }

        /// <param name="pseudoHeaderOrder">The order of the pseudo-headers when the header block is a request</param>
        internal ReadOnlySpan<byte> Encode(
            ReadOnlyMemory<char> headerContent, Span<byte> buffer, bool isHttps,
            H2PseudoHeaderOrder pseudoHeaderOrder)
        {
            var offset = 0;

            // Hot path: stream parse + encode in a single pass via a ref-struct enumerator,
            // avoiding the List<HeaderField> and iterator-state-machine allocations that used
            // to dominate the per-request cost.
            var reader = new Http11HeaderReader(headerContent, isHttps, pseudoHeaderOrder: pseudoHeaderOrder);

            while (reader.MoveNext()) {
                if (reader.Current.Name.Span.Equals(Http11Constants.TransferEncodingVerb.Span, StringComparison.OrdinalIgnoreCase))
                    continue;

                offset += Encode(reader.Current, buffer.Slice(offset));
            }

            return buffer.Slice(0, offset);
        }

        /// <summary>
        ///     Encode a list of header fields directly (used for HTTP trailers which have no status/request line).
        /// </summary>
        public ReadOnlySpan<byte> EncodeFields(IList<HeaderField> fields, Span<byte> buffer)
        {
            var offset = 0;

            foreach (var field in fields) {
                offset += Encode(field, buffer.Slice(offset));
            }

            return buffer.Slice(0, offset);
        }

        private int Encode(in HeaderField entry, in Span<byte> buffer)
        {
            if (Context.TryGetEntry(entry.Name, entry.Value, out var index)) {
                WritePrefix(buffer, 0x80, 1);

                return _primitiveOperation.WriteInt32(buffer, index, 7);
            }

            var saved = _codecSetting.EncodedHeaders.Contains(entry.Name);
            int length;

            if (Context.TryGetEntry(entry.Name, out index)) {
                if (saved) {
                    WritePrefix(buffer, 0x40, 2);
                    length = _primitiveOperation.WriteInt32(buffer, index, 6);
                }
                else {
                    WritePrefix(buffer, 0x0, 4);
                    length = _primitiveOperation.WriteInt32(buffer, index, 4);
                }
            }
            else {
                buffer[0] = (byte) (saved ? 0x40 : 0x0);
                length = 1 + WriteLowerCaseName(entry.Name.Span, buffer.Slice(1));
            }

            var valueBuffer = buffer.Slice(length);

            if (entry.Value.Length > valueBuffer.Length) {
                throw new HPackCodecException(
                    "Length of string value " +
                    $"({entry.Value.Length}) exceed the maximum buffer {valueBuffer.Length}");
            }

            length += InternalWriteString(entry.Value, valueBuffer).Length;

            if (saved)
                Context.Register(entry.Name.Span, entry.Value.Span);

            return length;
        }

        private int WriteLowerCaseName(ReadOnlySpan<char> name, Span<byte> buffer)
        {
            char[]? heapBuffer = null;

            try {
                var lowerCaseBuffer = name.Length < 1024
                    ? stackalloc char[name.Length]
                    : heapBuffer = ArrayPool<char>.Shared.Rent(name.Length);

                lowerCaseBuffer = lowerCaseBuffer.Slice(0, name.Length);
                name.ToLowerInvariant(lowerCaseBuffer);

                return InternalWriteString(lowerCaseBuffer, buffer).Length;
            }
            finally {
                if (heapBuffer != null)
                    ArrayPool<char>.Shared.Return(heapBuffer);
            }
        }

        private Span<byte> InternalWriteString(ReadOnlySpan<char> input, Span<byte> buffer)
        {
            return _primitiveOperation.WriteString(input, buffer,
                _codecSetting.MaxLengthUncompressedString < input.Length);
        }

        private Span<byte> InternalWriteString(ReadOnlyMemory<char> input, Span<byte> buffer)
        {
            return _primitiveOperation.WriteString(input.Span, buffer,
                _codecSetting.MaxLengthUncompressedString < input.Length);
        }

        private void WritePrefix(Span<byte> buffer, byte value, int suffix)
        {
            buffer[0] = (byte) (buffer[0] & (0xFF >> suffix));
            buffer[0] = (byte) (buffer[0] | value);
        }

        public static HPackEncoder Create(CodecSetting codeSetting)
        {
            var memoryProvider = ArrayPoolMemoryProvider<char>.Default;

            return new HPackEncoder(new EncodingContext(memoryProvider), codeSetting);
        }
    }
}
