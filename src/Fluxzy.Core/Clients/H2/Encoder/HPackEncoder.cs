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
        /// <param name="profile">
        ///     How the client whose request this is indexes its fields. Null, or a name it does
        ///     not hold, leaves the decision to <see cref="CodecSetting.EncodedHeaders" />.
        /// </param>
        internal ReadOnlySpan<byte> Encode(
            ReadOnlyMemory<char> headerContent, Span<byte> buffer, bool isHttps,
            H2PseudoHeaderOrder pseudoHeaderOrder, HPackEncodingProfile? profile = null)
        {
            var offset = 0;

            // Hot path: stream parse + encode in a single pass via a ref-struct enumerator,
            // avoiding the List<HeaderField> and iterator-state-machine allocations that used
            // to dominate the per-request cost.
            var reader = new Http11HeaderReader(headerContent, isHttps, pseudoHeaderOrder: pseudoHeaderOrder);

            while (reader.MoveNext()) {
                if (reader.Current.Name.Span.Equals(Http11Constants.TransferEncodingVerb.Span, StringComparison.OrdinalIgnoreCase))
                    continue;

                offset += Encode(reader.Current, buffer.Slice(offset), profile);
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
                offset += Encode(field, buffer.Slice(offset), null);
            }

            return buffer.Slice(0, offset);
        }

        private int Encode(in HeaderField entry, in Span<byte> buffer, HPackEncodingProfile? profile)
        {
            var indexing = HPackIndexing.None;
            var learned = profile != null && profile.TryGet(entry.Name, out indexing);

            int index;

            if (!(learned && indexing == HPackIndexing.Never)
                && Context.TryGetEntry(entry.Name, entry.Value, out index)) {
                WritePrefix(buffer, 0x80, 1);

                return _primitiveOperation.WriteInt32(buffer, index, 7);
            }

            if (!learned) {
                indexing = _codecSetting.EncodedHeaders.Contains(entry.Name)
                    ? HPackIndexing.Incremental
                    : HPackIndexing.None;
            }

            var saved = indexing == HPackIndexing.Incremental;
            var prefix = (byte) (indexing switch {
                HPackIndexing.Incremental => 0x40,
                HPackIndexing.Never => 0x10,
                _ => 0x0
            });

            int length;

            var huffman = profile?.Huffman ?? HPackHuffman.WhenShorter;

            var hasNameIndex = profile is { RefersToLastName: true }
                ? Context.TryGetLastEntry(entry.Name, out index)
                : Context.TryGetEntry(entry.Name, out index);

            if (hasNameIndex) {
                WritePrefix(buffer, prefix, saved ? 2 : 4);
                length = _primitiveOperation.WriteInt32(buffer, index, saved ? 6 : 4);
            }
            else {
                buffer[0] = prefix;
                length = 1 + WriteLowerCaseName(entry.Name.Span, buffer.Slice(1), huffman);
            }

            var valueBuffer = buffer.Slice(length);

            if (entry.Value.Length > valueBuffer.Length) {
                throw new HPackCodecException(
                    "Length of string value " +
                    $"({entry.Value.Length}) exceed the maximum buffer {valueBuffer.Length}");
            }

            length += _primitiveOperation.WriteString(entry.Value.Span, valueBuffer, huffman).Length;

            if (saved)
                Context.Register(entry.Name.Span, entry.Value.Span);

            return length;
        }

        private int WriteLowerCaseName(ReadOnlySpan<char> name, Span<byte> buffer, HPackHuffman huffman)
        {
            char[]? heapBuffer = null;

            try {
                var lowerCaseBuffer = name.Length < 1024
                    ? stackalloc char[name.Length]
                    : heapBuffer = ArrayPool<char>.Shared.Rent(name.Length);

                lowerCaseBuffer = lowerCaseBuffer.Slice(0, name.Length);
                name.ToLowerInvariant(lowerCaseBuffer);

                return _primitiveOperation.WriteString(lowerCaseBuffer, buffer, huffman).Length;
            }
            finally {
                if (heapBuffer != null)
                    ArrayPool<char>.Shared.Return(heapBuffer);
            }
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
