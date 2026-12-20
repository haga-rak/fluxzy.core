// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers.Binary;

namespace Fluxzy.Core.ClientHello
{
    /// <summary>
    ///     Where a ClientHello sits in the TLS records that carry it.
    /// </summary>
    internal readonly struct ClientHelloFrame
    {
        public ClientHelloFrame(int requiredLength, int rawLength, int handshakeLength, int recordCount)
        {
            RequiredLength = requiredLength;
            RawLength = rawLength;
            HandshakeLength = handshakeLength;
            RecordCount = recordCount;
        }

        /// <summary>
        ///     When more data is needed: how many bytes, counted from the first one, must be
        ///     available before looking again.
        /// </summary>
        public int RequiredLength { get; }

        /// <summary>
        ///     When the ClientHello is complete: the length of the records that hold it.
        /// </summary>
        public int RawLength { get; }

        /// <summary>
        ///     When the ClientHello is complete: the length of the handshake message, header included.
        /// </summary>
        public int HandshakeLength { get; }

        /// <summary>
        ///     When the ClientHello is complete: how many records it is spread over.
        /// </summary>
        public int RecordCount { get; }
    }

    /// <summary>
    ///     Locates a ClientHello in the first bytes a client sends: one TLS record in practice,
    ///     several when the client fragments its handshake. Pure functions over the bytes
    ///     received so far: they never throw and never read outside the span they are given.
    /// </summary>
    internal static class ClientHelloFraming
    {
        public const int RecordHeaderLength = 5;

        /// <summary>
        ///     Largest payload of a TLS record (RFC 8446, 5.1).
        /// </summary>
        public const int MaxRecordPayloadLength = 16384;

        /// <summary>
        ///     Beyond this many bytes, record headers included, the search is given up.
        /// </summary>
        public const int MaxRawLength = 2 * MaxRecordPayloadLength;

        private const byte HandshakeContentType = 0x16;
        private const byte ClientHelloHandshakeType = 0x01;
        private const byte TlsMajorVersion = 0x03;
        private const int HandshakeHeaderLength = 4;

        /// <summary>
        ///     Tells whether <paramref name="data" /> holds a whole ClientHello, and if not, whether
        ///     it still can and how many bytes are needed to know more.
        /// </summary>
        public static ClientHelloParseStatus Inspect(ReadOnlySpan<byte> data, out ClientHelloFrame frame)
        {
            frame = default;

            Span<byte> handshakeHeader = stackalloc byte[HandshakeHeaderLength];
            var position = 0;
            var assembled = 0;
            var recordCount = 0;

            while (true) {
                var rejection = position == 0 ? ClientHelloParseStatus.NotClientHello : ClientHelloParseStatus.Malformed;

                // Reject on the bytes that are already there, without waiting for a full header.
                if (data.Length > position && data[position] != HandshakeContentType)
                    return rejection;

                if (data.Length > position + 1 && data[position + 1] != TlsMajorVersion)
                    return rejection;

                if (data.Length < position + RecordHeaderLength) {
                    frame = new ClientHelloFrame(position + RecordHeaderLength, 0, 0, 0);

                    return ClientHelloParseStatus.Incomplete;
                }

                var payloadLength = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(position + 3));

                if (payloadLength == 0 || payloadLength > MaxRecordPayloadLength)
                    return ClientHelloParseStatus.Malformed;

                var payloadStart = position + RecordHeaderLength;
                var end = payloadStart + payloadLength;

                if (end > MaxRawLength)
                    return ClientHelloParseStatus.TooLarge;

                var available = data.Slice(payloadStart, Math.Min(payloadLength, data.Length - payloadStart));

                // The handshake header may be cut anywhere, even across records.
                if (assembled < HandshakeHeaderLength) {
                    var missing = Math.Min(HandshakeHeaderLength - assembled, available.Length);
                    available.Slice(0, missing).CopyTo(handshakeHeader.Slice(assembled));

                    var known = assembled + missing;

                    if (known >= 1 && handshakeHeader[0] != ClientHelloHandshakeType)
                        return ClientHelloParseStatus.NotClientHello;

                    if (known >= HandshakeHeaderLength && GetBodyLength(handshakeHeader) > ClientHelloParser.MaxBodyLength)
                        return ClientHelloParseStatus.TooLarge;
                }

                if (data.Length < end) {
                    frame = new ClientHelloFrame(end, 0, 0, 0);

                    return ClientHelloParseStatus.Incomplete;
                }

                assembled += payloadLength;
                recordCount++;

                if (assembled >= HandshakeHeaderLength) {
                    var handshakeLength = HandshakeHeaderLength + GetBodyLength(handshakeHeader);

                    if (assembled >= handshakeLength) {
                        frame = new ClientHelloFrame(0, end, handshakeLength, recordCount);

                        return ClientHelloParseStatus.Success;
                    }
                }

                position = end;
            }
        }

        /// <summary>
        ///     Gives the handshake message located by <see cref="Inspect" />. When it sits in a
        ///     single record the result is a slice of <paramref name="data" />. Otherwise the
        ///     record payloads are joined into <paramref name="scratch" />, which must be at least
        ///     <see cref="ClientHelloFrame.HandshakeLength" /> long.
        /// </summary>
        public static bool TryGetHandshake(
            ReadOnlySpan<byte> data, ClientHelloFrame frame, Span<byte> scratch, out ReadOnlySpan<byte> handshake)
        {
            handshake = default;

            if (frame.HandshakeLength <= 0 || frame.RawLength > data.Length)
                return false;

            if (frame.RecordCount == 1) {
                if (RecordHeaderLength + frame.HandshakeLength > frame.RawLength)
                    return false;

                handshake = data.Slice(RecordHeaderLength, frame.HandshakeLength);

                return true;
            }

            if (scratch.Length < frame.HandshakeLength)
                return false;

            var position = 0;
            var copied = 0;

            while (copied < frame.HandshakeLength) {
                if (position + RecordHeaderLength > frame.RawLength)
                    return false;

                var payloadLength = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(position + 3));
                var payloadStart = position + RecordHeaderLength;

                if (payloadStart + payloadLength > frame.RawLength)
                    return false;

                var take = Math.Min(payloadLength, frame.HandshakeLength - copied);

                data.Slice(payloadStart, take).CopyTo(scratch.Slice(copied));
                copied += take;
                position = payloadStart + payloadLength;
            }

            handshake = scratch.Slice(0, frame.HandshakeLength);

            return true;
        }

        private static int GetBodyLength(ReadOnlySpan<byte> handshakeHeader)
        {
            return (handshakeHeader[1] << 16) | (handshakeHeader[2] << 8) | handshakeHeader[3];
        }
    }
}
