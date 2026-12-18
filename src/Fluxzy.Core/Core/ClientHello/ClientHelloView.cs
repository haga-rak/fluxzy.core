// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;

namespace Fluxzy.Core.ClientHello
{
    /// <summary>
    ///     A parsed ClientHello, as slices of the buffer it was read from. Nothing is copied:
    ///     the view is only valid as long as that buffer is.
    /// </summary>
    internal ref struct ClientHelloView
    {
        /// <summary>
        ///     Length of the handshake message, its 4 bytes header included.
        /// </summary>
        public int MessageLength;

        /// <summary>
        ///     The legacy_version field. TLS 1.3 clients send 0x0303 here and announce the real
        ///     versions in <see cref="SupportedVersions" />.
        /// </summary>
        public ushort LegacyVersion;

        /// <summary>
        ///     Cipher suites, two bytes each, in the order the client sent them.
        /// </summary>
        public ReadOnlySpan<byte> CipherSuites;

        public ReadOnlySpan<byte> CompressionMethods;

        /// <summary>
        ///     The extension block without its length prefix. Empty when the client sent none.
        /// </summary>
        public ReadOnlySpan<byte> Extensions;

        public int ExtensionCount;

        /// <summary>
        ///     True when the server_name extension is present, whatever it contains.
        /// </summary>
        public bool HasServerNameExtension;

        /// <summary>
        ///     The first host_name entry of the server_name extension. Empty when there is none.
        /// </summary>
        public ReadOnlySpan<byte> ServerName;

        /// <summary>
        ///     Named groups, two bytes each.
        /// </summary>
        public ReadOnlySpan<byte> SupportedGroups;

        public ReadOnlySpan<byte> EcPointFormats;

        /// <summary>
        ///     Signature schemes, two bytes each.
        /// </summary>
        public ReadOnlySpan<byte> SignatureAlgorithms;

        /// <summary>
        ///     Protocol names, each one prefixed by its length on one byte.
        /// </summary>
        public ReadOnlySpan<byte> AlpnProtocols;

        /// <summary>
        ///     Protocol versions, two bytes each.
        /// </summary>
        public ReadOnlySpan<byte> SupportedVersions;

        /// <summary>
        ///     Key share entries: a group on two bytes followed by a key prefixed by its length on two bytes.
        /// </summary>
        public ReadOnlySpan<byte> KeyShares;

        public readonly ClientHelloExtensionEnumerator EnumerateExtensions()
        {
            return new ClientHelloExtensionEnumerator(Extensions);
        }
    }

    /// <summary>
    ///     Walks an extension block. Stops at the first entry that does not fit, so it is safe on
    ///     a block that was not validated.
    /// </summary>
    internal ref struct ClientHelloExtensionEnumerator
    {
        private TlsVectorReader _reader;

        public ClientHelloExtensionEnumerator(ReadOnlySpan<byte> extensions)
        {
            _reader = new TlsVectorReader(extensions);
            Type = 0;
            Data = default;
        }

        public ushort Type { get; private set; }

        public ReadOnlySpan<byte> Data { get; private set; }

        public bool MoveNext()
        {
            if (!_reader.TryReadUInt16(out var type) || !_reader.TryReadVector16(out var data))
                return false;

            Type = type;
            Data = data;

            return true;
        }
    }
}
