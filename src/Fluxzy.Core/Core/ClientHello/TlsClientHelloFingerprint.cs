// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Fluxzy.Clients.Ssl.Mirror;

namespace Fluxzy.Core.ClientHello
{
    /// <summary>
    ///     What a ClientHello says about the software that sent it: everything a client repeats
    ///     from one connection to the next, and nothing that changes each time (random, session
    ///     id, key share values, server name, tickets, padding).
    ///     GREASE code points (RFC 8701) are all replaced by
    ///     <see cref="TlsExtensionTypes.NormalizedGrease" />, so their position is kept while two
    ///     ClientHello of the same client compare equal.
    ///     Instances are immutable, except for the one-way flag <see cref="ExtensionOrderVaries" />.
    /// </summary>
    internal sealed class TlsClientHelloFingerprint
    {
        private readonly ushort[] _cipherSuites;
        private readonly byte[] _compressionMethods;
        private readonly ushort[] _extensions;
        private readonly ushort[] _supportedGroups;
        private readonly byte[] _ecPointFormats;
        private readonly ushort[] _signatureAlgorithms;
        private readonly ushort[] _supportedVersions;
        private readonly ushort[] _keyShareGroups;
        private readonly string[] _alpnProtocols;
        private readonly OpaqueExtension[] _opaqueExtensions;

        private volatile bool _extensionOrderVaries;

        private string? _ja3;
        private string? _ja3Hash;
        private string? _ja4;

        private ClientHelloMirror? _mirror;
        private ClientHelloMirror? _exactMirror;

        private TlsClientHelloFingerprint(
            ushort legacyVersion, ushort[] cipherSuites, byte[] compressionMethods, ushort[] extensions,
            ushort[] supportedGroups, byte[] ecPointFormats, ushort[] signatureAlgorithms,
            ushort[] supportedVersions, ushort[] keyShareGroups, string[] alpnProtocols,
            OpaqueExtension[] opaqueExtensions)
        {
            LegacyVersion = legacyVersion;
            _cipherSuites = cipherSuites;
            _compressionMethods = compressionMethods;
            _extensions = extensions;
            _supportedGroups = supportedGroups;
            _ecPointFormats = ecPointFormats;
            _signatureAlgorithms = signatureAlgorithms;
            _supportedVersions = supportedVersions;
            _keyShareGroups = keyShareGroups;
            _alpnProtocols = alpnProtocols;
            _opaqueExtensions = opaqueExtensions;
        }

        /// <summary>
        ///     The legacy_version field, 0x0303 for TLS 1.2 and TLS 1.3 clients.
        /// </summary>
        public ushort LegacyVersion { get; }

        /// <summary>
        ///     Cipher suites in the order the client sent them.
        /// </summary>
        public ReadOnlySpan<ushort> CipherSuites => _cipherSuites;

        public ReadOnlySpan<byte> CompressionMethods => _compressionMethods;

        /// <summary>
        ///     Extension types in the order of the first ClientHello that produced this instance.
        ///     See <see cref="ExtensionOrderVaries" />.
        /// </summary>
        public ReadOnlySpan<ushort> Extensions => _extensions;

        public ReadOnlySpan<ushort> SupportedGroups => _supportedGroups;

        public ReadOnlySpan<byte> EcPointFormats => _ecPointFormats;

        public ReadOnlySpan<ushort> SignatureAlgorithms => _signatureAlgorithms;

        public ReadOnlySpan<ushort> SupportedVersions => _supportedVersions;

        /// <summary>
        ///     The groups the client sent a key share for, without the keys.
        /// </summary>
        public ReadOnlySpan<ushort> KeyShareGroups => _keyShareGroups;

        /// <summary>
        ///     ALPN protocol names in the order of preference of the client. Each name is decoded
        ///     as Latin-1, so a char is exactly one byte of the wire value.
        /// </summary>
        public IReadOnlyList<string> AlpnProtocols => _alpnProtocols;

        /// <summary>
        ///     True once two ClientHello that are otherwise identical were seen with their
        ///     extensions in a different order, which is what a client that shuffles them does.
        ///     When true, the order of <see cref="Extensions" /> and <see cref="Ja3" /> are those of
        ///     one connection among others. Never set on an instance that is not held by a cache.
        /// </summary>
        public bool ExtensionOrderVaries => _extensionOrderVaries;

        /// <summary>
        ///     JA3 in its readable form: version, ciphers, extensions, groups and point formats.
        /// </summary>
        public string Ja3 => _ja3 ??= ClientHelloFingerprintFormatter.BuildJa3(this);

        /// <summary>
        ///     MD5 of <see cref="Ja3" />, in lowercase hexadecimal.
        /// </summary>
        public string Ja3Hash => _ja3Hash ??= ClientHelloFingerprintFormatter.BuildJa3Hash(Ja3);

        /// <summary>
        ///     JA4, which does not depend on the order of ciphers and extensions.
        /// </summary>
        public string Ja4 => _ja4 ??= ClientHelloFingerprintFormatter.BuildJa4(this);

        /// <summary>
        ///     The last answer of a <see cref="TlsClientDatabase" /> about this fingerprint.
        /// </summary>
        internal TlsClientLookup? ClientLookup { get; set; }

        /// <summary>
        ///     The ClientHello that mirrors this fingerprint upstream, made on first use: one
        ///     that offers everything (<paramref name="exact" />), one that leaves out what
        ///     cannot be negotiated. Every caller gets the same instance, which is what lets
        ///     upstream connections be shared between the clients that have this fingerprint.
        /// </summary>
        internal ClientHelloMirror GetOrAddMirror(
            bool exact, Func<TlsClientHelloFingerprint, ClientHelloMirror> factory)
        {
            ref var slot = ref exact ? ref _exactMirror : ref _mirror;
            var mirror = Volatile.Read(ref slot);

            if (mirror != null)
                return mirror;

            mirror = factory(this);

            return Interlocked.CompareExchange(ref slot, mirror, null) ?? mirror;
        }

        public bool HasExtension(ushort type)
        {
            return _extensions.AsSpan().IndexOf(type) >= 0;
        }

        /// <summary>
        ///     Gives the raw payload of an extension that has no dedicated list here. False when
        ///     the extension is absent, has a dedicated list, changes at each connection, or is
        ///     larger than <see cref="TlsExtensionTypes.MaxOpaquePayloadLength" />.
        /// </summary>
        public bool TryGetOpaqueExtension(ushort type, out ReadOnlyMemory<byte> payload)
        {
            foreach (var extension in _opaqueExtensions) {
                if (extension.Type != type)
                    continue;

                payload = extension.Payload;

                return true;
            }

            payload = default;

            return false;
        }

        internal void MarkExtensionOrderVaries()
        {
            _extensionOrderVaries = true;
        }

        /// <summary>
        ///     True when the extensions of <paramref name="view" /> come in the same order as here.
        /// </summary>
        internal bool HasSameExtensionOrder(in ClientHelloView view)
        {
            var enumerator = view.EnumerateExtensions();
            var index = 0;

            while (enumerator.MoveNext()) {
                if (index == _extensions.Length
                    || _extensions[index] != TlsExtensionTypes.NormalizeGrease(enumerator.Type))
                    return false;

                index++;
            }

            return index == _extensions.Length;
        }

        public static TlsClientHelloFingerprint Create(in ClientHelloView view)
        {
            var extensions = view.ExtensionCount == 0 ? Array.Empty<ushort>() : new ushort[view.ExtensionCount];
            List<OpaqueExtension>? opaqueExtensions = null;

            var enumerator = view.EnumerateExtensions();
            var index = 0;

            while (enumerator.MoveNext() && index < extensions.Length) {
                extensions[index++] = TlsExtensionTypes.NormalizeGrease(enumerator.Type);

                if (TlsExtensionTypes.Classify(enumerator.Type, enumerator.Data.Length)
                    != ClientHelloExtensionKind.Opaque)
                    continue;

                opaqueExtensions ??= new List<OpaqueExtension>();
                opaqueExtensions.Add(new OpaqueExtension(enumerator.Type, enumerator.Data.ToArray()));
            }

            return new TlsClientHelloFingerprint(
                view.LegacyVersion,
                ReadUInt16List(view.CipherSuites),
                view.CompressionMethods.ToArray(),
                extensions,
                ReadUInt16List(view.SupportedGroups),
                view.EcPointFormats.ToArray(),
                ReadUInt16List(view.SignatureAlgorithms),
                ReadUInt16List(view.SupportedVersions),
                ReadKeyShareGroups(view.KeyShares),
                ReadAlpnProtocols(view.AlpnProtocols),
                opaqueExtensions?.ToArray() ?? Array.Empty<OpaqueExtension>());
        }

        private static ushort[] ReadUInt16List(ReadOnlySpan<byte> data)
        {
            if (data.Length < 2)
                return Array.Empty<ushort>();

            var result = new ushort[data.Length / 2];

            for (var i = 0; i < result.Length; i++) {
                result[i] = TlsExtensionTypes.NormalizeGrease(
                    BinaryPrimitives.ReadUInt16BigEndian(data.Slice(i * 2)));
            }

            return result;
        }

        private static ushort[] ReadKeyShareGroups(ReadOnlySpan<byte> keyShares)
        {
            if (keyShares.IsEmpty)
                return Array.Empty<ushort>();

            var result = new List<ushort>(2);
            var reader = new TlsVectorReader(keyShares);

            while (reader.TryReadUInt16(out var group) && reader.TryReadVector16(out _)) {
                result.Add(TlsExtensionTypes.NormalizeGrease(group));
            }

            return result.ToArray();
        }

        private static string[] ReadAlpnProtocols(ReadOnlySpan<byte> protocols)
        {
            if (protocols.IsEmpty)
                return Array.Empty<string>();

            var result = new List<string>(2);
            var reader = new TlsVectorReader(protocols);

            while (reader.TryReadVector8(out var name)) {
                result.Add(Encoding.Latin1.GetString(name));
            }

            return result.ToArray();
        }

        private readonly struct OpaqueExtension
        {
            public OpaqueExtension(ushort type, byte[] payload)
            {
                Type = type;
                Payload = payload;
            }

            public ushort Type { get; }

            public byte[] Payload { get; }
        }
    }
}
