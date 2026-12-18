// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers.Binary;

namespace Fluxzy.Core.ClientHello
{
    /// <summary>
    ///     Forward-only cursor over TLS wire data. Every read is bounds-checked and atomic:
    ///     a read that fails returns false and leaves the cursor where it was.
    /// </summary>
    internal ref struct TlsVectorReader
    {
        private ReadOnlySpan<byte> _remaining;

        public TlsVectorReader(ReadOnlySpan<byte> data)
        {
            _remaining = data;
        }

        public int Remaining => _remaining.Length;

        public bool IsEmpty => _remaining.IsEmpty;

        public bool TryReadUInt8(out byte value)
        {
            if (_remaining.Length < 1) {
                value = 0;

                return false;
            }

            value = _remaining[0];
            _remaining = _remaining.Slice(1);

            return true;
        }

        public bool TryReadUInt16(out ushort value)
        {
            if (_remaining.Length < 2) {
                value = 0;

                return false;
            }

            value = BinaryPrimitives.ReadUInt16BigEndian(_remaining);
            _remaining = _remaining.Slice(2);

            return true;
        }

        public bool TryReadUInt24(out int value)
        {
            if (_remaining.Length < 3) {
                value = 0;

                return false;
            }

            value = (_remaining[0] << 16) | (_remaining[1] << 8) | _remaining[2];
            _remaining = _remaining.Slice(3);

            return true;
        }

        public bool TryReadBytes(int length, out ReadOnlySpan<byte> value)
        {
            if (length < 0 || _remaining.Length < length) {
                value = default;

                return false;
            }

            value = _remaining.Slice(0, length);
            _remaining = _remaining.Slice(length);

            return true;
        }

        /// <summary>
        ///     Reads a vector whose length is carried on one byte.
        /// </summary>
        public bool TryReadVector8(out ReadOnlySpan<byte> value)
        {
            if (_remaining.Length < 1 || _remaining.Length - 1 < _remaining[0]) {
                value = default;

                return false;
            }

            value = _remaining.Slice(1, _remaining[0]);
            _remaining = _remaining.Slice(1 + value.Length);

            return true;
        }

        /// <summary>
        ///     Reads a vector whose length is carried on two bytes.
        /// </summary>
        public bool TryReadVector16(out ReadOnlySpan<byte> value)
        {
            if (_remaining.Length < 2) {
                value = default;

                return false;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(_remaining);

            if (_remaining.Length - 2 < length) {
                value = default;

                return false;
            }

            value = _remaining.Slice(2, length);
            _remaining = _remaining.Slice(2 + length);

            return true;
        }
    }
}
