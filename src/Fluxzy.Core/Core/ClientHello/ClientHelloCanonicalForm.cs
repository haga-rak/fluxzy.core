// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers.Binary;

namespace Fluxzy.Core.ClientHello
{
    /// <summary>
    ///     Serializes what identifies a ClientHello: two ClientHello yield the same
    ///     <see cref="TlsClientHelloFingerprint" /> when, and only when, their canonical forms are
    ///     the same bytes.
    ///     Extensions are written sorted by type, so a client that shuffles them keeps a single
    ///     identity. Cipher suites, groups and the other lists keep their order.
    /// </summary>
    internal static class ClientHelloCanonicalForm
    {
        // legacy_version, cipher suites length, compression methods length, extension count.
        private const int FixedLength = 2 + 2 + 1 + 2;

        // An extension is written as type, kind and payload length: one byte more than its 4 bytes
        // header on the wire, and one more when the wire carries the list length on a single byte.
        private const int ExtensionOverhead = 2;

        private const int ExtensionHeaderLength = 4;

        /// <summary>
        ///     An upper bound of the canonical form length, to size the destination.
        /// </summary>
        public static int GetMaxLength(in ClientHelloView view)
        {
            return FixedLength + view.MessageLength + view.ExtensionCount * ExtensionOverhead;
        }

        public static bool TryWrite(in ClientHelloView view, Span<byte> destination, out int written)
        {
            written = 0;

            if (view.ExtensionCount > ClientHelloParser.MaxExtensionCount)
                return false;

            var writer = new Writer(destination);

            if (!writer.TryWriteUInt16(view.LegacyVersion)
                || !writer.TryWriteUInt16((ushort) view.CipherSuites.Length)
                || !writer.TryWriteUInt16List(view.CipherSuites)
                || !writer.TryWriteUInt8((byte) view.CompressionMethods.Length)
                || !writer.TryWriteBytes(view.CompressionMethods)
                || !writer.TryWriteUInt16((ushort) view.ExtensionCount))
                return false;

            // Each key holds the normalized type in its high bits and the offset of the extension
            // in its low bits: sorting the keys sorts by type and keeps the order of the
            // extensions that share a type once normalized (GREASE).
            Span<uint> keys = stackalloc uint[ClientHelloParser.MaxExtensionCount];
            var count = 0;
            var offset = 0;
            var enumerator = view.EnumerateExtensions();

            while (enumerator.MoveNext() && count < keys.Length) {
                keys[count++] = ((uint) TlsExtensionTypes.NormalizeGrease(enumerator.Type) << 16) | (uint) offset;
                offset += ExtensionHeaderLength + enumerator.Data.Length;
            }

            if (count != view.ExtensionCount)
                return false;

            keys = keys.Slice(0, count);
            Sort(keys);

            foreach (var key in keys) {
                if (!TryWriteExtension(ref writer, view, (int) (key & 0xFFFF)))
                    return false;
            }

            written = writer.Written;

            return true;
        }

        /// <summary>
        ///     Insertion sort: there are about twenty keys, most often already in order.
        /// </summary>
        private static void Sort(Span<uint> keys)
        {
            for (var i = 1; i < keys.Length; i++) {
                var key = keys[i];
                var j = i - 1;

                while (j >= 0 && keys[j] > key) {
                    keys[j + 1] = keys[j];
                    j--;
                }

                keys[j + 1] = key;
            }
        }

        private static bool TryWriteExtension(ref Writer writer, in ClientHelloView view, int offset)
        {
            var enumerator = new ClientHelloExtensionEnumerator(view.Extensions.Slice(offset));

            if (!enumerator.MoveNext())
                return false;

            var type = enumerator.Type;
            var kind = TlsExtensionTypes.Classify(type, enumerator.Data.Length);

            if (!writer.TryWriteUInt16(TlsExtensionTypes.NormalizeGrease(type))
                || !writer.TryWriteUInt8((byte) kind))
                return false;

            switch (kind) {
                case ClientHelloExtensionKind.Opaque:
                    return writer.TryWriteUInt16((ushort) enumerator.Data.Length)
                           && writer.TryWriteBytes(enumerator.Data);

                case ClientHelloExtensionKind.Typed:
                    return TryWriteTypedExtension(ref writer, view, type);

                default:
                    return writer.TryWriteUInt16(0);
            }
        }

        private static bool TryWriteTypedExtension(ref Writer writer, in ClientHelloView view, ushort type)
        {
            switch (type) {
                case TlsExtensionTypes.SupportedGroups:
                    return writer.TryWriteUInt16((ushort) view.SupportedGroups.Length)
                           && writer.TryWriteUInt16List(view.SupportedGroups);

                case TlsExtensionTypes.SignatureAlgorithms:
                    return writer.TryWriteUInt16((ushort) view.SignatureAlgorithms.Length)
                           && writer.TryWriteUInt16List(view.SignatureAlgorithms);

                case TlsExtensionTypes.SupportedVersions:
                    return writer.TryWriteUInt16((ushort) view.SupportedVersions.Length)
                           && writer.TryWriteUInt16List(view.SupportedVersions);

                case TlsExtensionTypes.EcPointFormats:
                    return writer.TryWriteUInt16((ushort) view.EcPointFormats.Length)
                           && writer.TryWriteBytes(view.EcPointFormats);

                case TlsExtensionTypes.ApplicationLayerProtocolNegotiation:
                    return writer.TryWriteUInt16((ushort) view.AlpnProtocols.Length)
                           && writer.TryWriteBytes(view.AlpnProtocols);

                case TlsExtensionTypes.KeyShare:
                    return TryWriteKeyShareGroups(ref writer, view.KeyShares);

                default:
                    return false;
            }
        }

        private static bool TryWriteKeyShareGroups(ref Writer writer, ReadOnlySpan<byte> keyShares)
        {
            var reader = new TlsVectorReader(keyShares);
            var groupCount = 0;

            while (reader.TryReadUInt16(out _) && reader.TryReadVector16(out _)) {
                groupCount++;
            }

            if (!writer.TryWriteUInt16((ushort) (groupCount * 2)))
                return false;

            reader = new TlsVectorReader(keyShares);

            while (reader.TryReadUInt16(out var group) && reader.TryReadVector16(out _)) {
                if (!writer.TryWriteUInt16(TlsExtensionTypes.NormalizeGrease(group)))
                    return false;
            }

            return true;
        }

        private ref struct Writer
        {
            private readonly Span<byte> _destination;

            public Writer(Span<byte> destination)
            {
                _destination = destination;
                Written = 0;
            }

            public int Written { get; private set; }

            public bool TryWriteUInt8(byte value)
            {
                if (_destination.Length - Written < 1)
                    return false;

                _destination[Written++] = value;

                return true;
            }

            public bool TryWriteUInt16(ushort value)
            {
                if (_destination.Length - Written < 2)
                    return false;

                BinaryPrimitives.WriteUInt16BigEndian(_destination.Slice(Written), value);
                Written += 2;

                return true;
            }

            public bool TryWriteBytes(ReadOnlySpan<byte> value)
            {
                if (_destination.Length - Written < value.Length)
                    return false;

                value.CopyTo(_destination.Slice(Written));
                Written += value.Length;

                return true;
            }

            /// <summary>
            ///     Copies a list of two-byte values, with every GREASE value normalized.
            /// </summary>
            public bool TryWriteUInt16List(ReadOnlySpan<byte> values)
            {
                if (values.Length % 2 != 0 || _destination.Length - Written < values.Length)
                    return false;

                for (var i = 0; i < values.Length; i += 2) {
                    var value = TlsExtensionTypes.NormalizeGrease(
                        BinaryPrimitives.ReadUInt16BigEndian(values.Slice(i)));

                    BinaryPrimitives.WriteUInt16BigEndian(_destination.Slice(Written), value);
                    Written += 2;
                }

                return true;
            }
        }
    }
}
