// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;

namespace Fluxzy.Core.ClientHello
{
    /// <summary>
    ///     Parses a TLS ClientHello handshake message. The parser never throws and never reads
    ///     outside the span it is given.
    ///     It is strict on framing: every length field must describe exactly the data that
    ///     follows. It does not judge values: an unknown cipher suite, an unknown extension or
    ///     an empty list is reported as it is.
    /// </summary>
    internal static class ClientHelloParser
    {
        /// <summary>
        ///     Largest ClientHello body the parser looks at. A real one is below 4 KB, post-quantum
        ///     key share included.
        /// </summary>
        public const int MaxBodyLength = 16384;

        public const int MaxExtensionCount = 64;

        private const int HandshakeHeaderLength = 4;
        private const byte ClientHelloHandshakeType = 0x01;
        private const int RandomLength = 32;
        private const byte HostNameType = 0x00;

        /// <summary>
        ///     Parses a handshake message: the type on one byte, the body length on three bytes,
        ///     then the body. Bytes that follow the message are ignored.
        /// </summary>
        public static ClientHelloParseStatus TryParse(ReadOnlySpan<byte> handshake, out ClientHelloView view)
        {
            view = default;

            if (handshake.Length >= 1 && handshake[0] != ClientHelloHandshakeType)
                return ClientHelloParseStatus.NotClientHello;

            if (handshake.Length < HandshakeHeaderLength)
                return ClientHelloParseStatus.Incomplete;

            var bodyLength = (handshake[1] << 16) | (handshake[2] << 8) | handshake[3];

            if (bodyLength > MaxBodyLength)
                return ClientHelloParseStatus.TooLarge;

            if (handshake.Length - HandshakeHeaderLength < bodyLength)
                return ClientHelloParseStatus.Incomplete;

            var status = ParseBody(handshake.Slice(HandshakeHeaderLength, bodyLength), ref view);

            if (status != ClientHelloParseStatus.Success) {
                view = default;

                return status;
            }

            view.MessageLength = HandshakeHeaderLength + bodyLength;

            return ClientHelloParseStatus.Success;
        }

        private static ClientHelloParseStatus ParseBody(ReadOnlySpan<byte> body, ref ClientHelloView view)
        {
            var reader = new TlsVectorReader(body);

            if (!reader.TryReadUInt16(out view.LegacyVersion)
                || !reader.TryReadBytes(RandomLength, out _)
                || !reader.TryReadVector8(out _) // legacy_session_id
                || !reader.TryReadVector16(out view.CipherSuites)
                || !reader.TryReadVector8(out view.CompressionMethods))
                return ClientHelloParseStatus.Malformed;

            if (view.CipherSuites.Length % 2 != 0)
                return ClientHelloParseStatus.Malformed;

            // A ClientHello older than TLS 1.2 may stop here, without any extension block.
            if (reader.IsEmpty)
                return ClientHelloParseStatus.Success;

            if (!reader.TryReadVector16(out view.Extensions) || !reader.IsEmpty)
                return ClientHelloParseStatus.Malformed;

            return ParseExtensions(ref view);
        }

        private static ClientHelloParseStatus ParseExtensions(ref ClientHelloView view)
        {
            var reader = new TlsVectorReader(view.Extensions);
            Span<ushort> seenTypes = stackalloc ushort[MaxExtensionCount];
            var count = 0;

            while (!reader.IsEmpty) {
                if (!reader.TryReadUInt16(out var type) || !reader.TryReadVector16(out var data))
                    return ClientHelloParseStatus.Malformed;

                if (count == MaxExtensionCount)
                    return ClientHelloParseStatus.TooLarge;

                // RFC 8446, 4.2: there must not be more than one extension of the same type.
                if (seenTypes.Slice(0, count).IndexOf(type) >= 0)
                    return ClientHelloParseStatus.Malformed;

                seenTypes[count++] = type;

                if (!TryReadKnownExtension(type, data, ref view))
                    return ClientHelloParseStatus.Malformed;
            }

            view.ExtensionCount = count;

            return ClientHelloParseStatus.Success;
        }

        private static bool TryReadKnownExtension(ushort type, ReadOnlySpan<byte> data, ref ClientHelloView view)
        {
            switch (type) {
                case TlsExtensionTypes.ServerName:
                    view.HasServerNameExtension = true;

                    return TryReadServerName(data, out view.ServerName);

                case TlsExtensionTypes.SupportedGroups:
                    return TryReadWholeVector16(data, 2, out view.SupportedGroups);

                case TlsExtensionTypes.EcPointFormats:
                    return TryReadWholeVector8(data, 1, out view.EcPointFormats);

                case TlsExtensionTypes.SignatureAlgorithms:
                    return TryReadWholeVector16(data, 2, out view.SignatureAlgorithms);

                case TlsExtensionTypes.ApplicationLayerProtocolNegotiation:
                    return TryReadWholeVector16(data, 1, out view.AlpnProtocols)
                           && IsListOfVector8(view.AlpnProtocols);

                case TlsExtensionTypes.SupportedVersions:
                    return TryReadWholeVector8(data, 2, out view.SupportedVersions);

                case TlsExtensionTypes.KeyShare:
                    return TryReadWholeVector16(data, 1, out view.KeyShares)
                           && IsListOfKeyShareEntries(view.KeyShares);

                default:
                    return true;
            }
        }

        /// <summary>
        ///     Reads a vector that must fill the whole of <paramref name="data" /> and whose length
        ///     must be a multiple of <paramref name="itemLength" />.
        /// </summary>
        private static bool TryReadWholeVector16(ReadOnlySpan<byte> data, int itemLength, out ReadOnlySpan<byte> value)
        {
            var reader = new TlsVectorReader(data);

            return reader.TryReadVector16(out value) && reader.IsEmpty && value.Length % itemLength == 0;
        }

        private static bool TryReadWholeVector8(ReadOnlySpan<byte> data, int itemLength, out ReadOnlySpan<byte> value)
        {
            var reader = new TlsVectorReader(data);

            return reader.TryReadVector8(out value) && reader.IsEmpty && value.Length % itemLength == 0;
        }

        private static bool TryReadServerName(ReadOnlySpan<byte> data, out ReadOnlySpan<byte> hostName)
        {
            hostName = default;

            if (!TryReadWholeVector16(data, 1, out var list))
                return false;

            var reader = new TlsVectorReader(list);
            var found = false;

            while (!reader.IsEmpty) {
                if (!reader.TryReadUInt8(out var nameType) || !reader.TryReadVector16(out var name))
                    return false;

                if (nameType != HostNameType || found)
                    continue;

                hostName = name;
                found = true;
            }

            return true;
        }

        private static bool IsListOfVector8(ReadOnlySpan<byte> list)
        {
            var reader = new TlsVectorReader(list);

            while (!reader.IsEmpty) {
                if (!reader.TryReadVector8(out _))
                    return false;
            }

            return true;
        }

        private static bool IsListOfKeyShareEntries(ReadOnlySpan<byte> list)
        {
            var reader = new TlsVectorReader(list);

            while (!reader.IsEmpty) {
                if (!reader.TryReadUInt16(out _) || !reader.TryReadVector16(out _))
                    return false;
            }

            return true;
        }
    }
}
