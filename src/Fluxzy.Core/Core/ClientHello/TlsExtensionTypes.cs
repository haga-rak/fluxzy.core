// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

namespace Fluxzy.Core.ClientHello
{
    /// <summary>
    ///     How an extension takes part in the identity of a ClientHello.
    /// </summary>
    internal enum ClientHelloExtensionKind : byte
    {
        /// <summary>
        ///     The payload changes from one connection to the next: only the presence counts.
        /// </summary>
        Volatile = 0,

        /// <summary>
        ///     The payload is decoded into a dedicated list.
        /// </summary>
        Typed = 1,

        /// <summary>
        ///     The payload is kept as raw bytes.
        /// </summary>
        Opaque = 2,

        /// <summary>
        ///     The payload is too large to be kept: only the presence counts.
        /// </summary>
        Oversized = 3
    }

    internal static class TlsExtensionTypes
    {
        public const ushort ServerName = 0;
        public const ushort SupportedGroups = 10;
        public const ushort EcPointFormats = 11;
        public const ushort SignatureAlgorithms = 13;
        public const ushort ApplicationLayerProtocolNegotiation = 16;
        public const ushort Padding = 21;
        public const ushort ExtendedMasterSecret = 23;
        public const ushort CompressCertificate = 27;
        public const ushort RecordSizeLimit = 28;
        public const ushort DelegatedCredential = 34;
        public const ushort SessionTicket = 35;
        public const ushort PreSharedKey = 41;
        public const ushort EarlyData = 42;
        public const ushort SupportedVersions = 43;
        public const ushort Cookie = 44;
        public const ushort KeyShare = 51;
        public const ushort TrustAnchors = 0xCA34;
        public const ushort EncryptedClientHello = 0xFE0D;
        public const ushort RenegotiationInfo = 0xFF01;

        /// <summary>
        ///     Largest payload kept for an extension the parser does not decode. A larger one is
        ///     most likely key material or a ticket, which says nothing about the client software.
        /// </summary>
        public const int MaxOpaquePayloadLength = 256;

        /// <summary>
        ///     The value every GREASE code point (RFC 8701) is replaced with, so that two
        ///     ClientHello from the same client compare equal.
        /// </summary>
        public const ushort NormalizedGrease = 0x0A0A;

        /// <summary>
        ///     True for the sixteen reserved values 0x0A0A, 0x1A1A ... 0xFAFA.
        /// </summary>
        public static bool IsGrease(ushort value)
        {
            return (value & 0x0F0F) == 0x0A0A && (value >> 8) == (value & 0xFF);
        }

        public static ushort NormalizeGrease(ushort value)
        {
            return IsGrease(value) ? NormalizedGrease : value;
        }

        public static ClientHelloExtensionKind Classify(ushort type, int payloadLength)
        {
            switch (type) {
                case SupportedGroups:
                case EcPointFormats:
                case SignatureAlgorithms:
                case ApplicationLayerProtocolNegotiation:
                case SupportedVersions:
                case KeyShare:
                    return ClientHelloExtensionKind.Typed;

                case ServerName:
                case Padding:
                case SessionTicket:
                case PreSharedKey:
                case Cookie:
                case EncryptedClientHello:
                    return ClientHelloExtensionKind.Volatile;
            }

            if (IsGrease(type))
                return ClientHelloExtensionKind.Volatile;

            return payloadLength > MaxOpaquePayloadLength
                ? ClientHelloExtensionKind.Oversized
                : ClientHelloExtensionKind.Opaque;
        }
    }
}
