// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Fluxzy.Clients.Ssl.BouncyCastle;
using Fluxzy.Core.ClientHello;

namespace Fluxzy.Clients.Ssl.Mirror
{
    /// <summary>
    ///     The ClientHello fluxzy sends upstream in place of its own, so that the remote sees the
    ///     TLS fingerprint of the client: the same cipher suites, extensions and parameters, in
    ///     the same order.
    ///     What belongs to one connection is not copied but made again for each upstream
    ///     connection: random, session id, server name, key shares, GREASE values, padding. A
    ///     resumption offer (pre_shared_key, early_data) is never carried over.
    ///     There are two ways to deal with what the TLS engine cannot negotiate, chosen by
    ///     <see cref="FingerprintMirrorPolicy" />:
    ///     - best effort leaves it out, since offering it makes the handshake fail as soon as
    ///     the server picks it, which the client itself would never see. What is missing is in
    ///     <see cref="LeftOut" /> when it changes the JA4, in <see cref="Adjusted" /> otherwise;
    ///     - exact offers it anyway, and lists it in <see cref="Unsupported" /> so that a
    ///     handshake that fails can say why.
    ///     An extension the engine does not know is replayed as the client sent it in both cases.
    ///     Instances do not change once made. There is one per client fingerprint and policy.
    /// </summary>
    internal sealed class ClientHelloMirror
    {
        private const ushort EmptyRenegotiationInfoScsv = 0x00FF;
        private const ushort FallbackScsv = 0x5600;

        private const ushort Tls10 = 0x0301;
        private const ushort Tls13 = 0x0304;

        private static readonly byte[] NullCompression = { 0 };

        /// <summary>
        ///     The mirror of a connection whose client sent no ClientHello fluxzy could read:
        ///     there is nothing to send.
        /// </summary>
        public static readonly ClientHelloMirror NoClientHello = new();

        private int _gapReported;

        private ClientHelloMirror()
        {
            CipherSuites = Array.Empty<ushort>();
            CompressionMethods = NullCompression;
            EngineVersions = Array.Empty<ushort>();
            SupportedGroups = Array.Empty<ushort>();
            KeyShareGroups = Array.Empty<ushort>();
            SignatureAlgorithms = Array.Empty<ushort>();
            AlpnProtocols = Array.Empty<string>();
            Extensions = Array.Empty<MirroredExtension>();
            LeftOut = Array.Empty<string>();
            Adjusted = Array.Empty<string>();
            Unsupported = Array.Empty<string>();
        }

        private ClientHelloMirror(TlsClientHelloFingerprint fingerprint, Builder builder)
        {
            Fingerprint = fingerprint;
            CipherSuites = builder.CipherSuites;
            CompressionMethods = builder.CompressionMethods;
            EngineVersions = builder.EngineVersions;
            SupportedGroups = builder.SupportedGroups;
            KeyShareGroups = builder.KeyShareGroups;
            SignatureAlgorithms = builder.SignatureAlgorithms;
            AlpnProtocols = fingerprint.AlpnProtocols;
            Extensions = builder.Extensions.ToArray();
            LeftOut = builder.LeftOut.ToArray();
            Adjusted = builder.Adjusted.ToArray();
            Unsupported = builder.Unsupported.ToArray();

            // An engine cannot start a handshake without a version of its own to offer.
            IsAvailable = EngineVersions.Length > 0
                          && (builder.Exact || HasNegotiableCipherSuite(CipherSuites));
        }

        /// <summary>
        ///     The fingerprint this mirror was made from. Null for <see cref="NoClientHello" />.
        /// </summary>
        public TlsClientHelloFingerprint? Fingerprint { get; }

        /// <summary>
        ///     False when there is nothing to send: no ClientHello from the client, or nothing
        ///     in it that the engine can start a handshake with.
        /// </summary>
        public bool IsAvailable { get; }

        /// <summary>
        ///     True when the ClientHello sent upstream has the JA4 of the client: the same TLS
        ///     version, cipher suites, extensions and signature algorithms.
        /// </summary>
        public bool KeepsFingerprint => IsAvailable && LeftOut.Count == 0;

        /// <summary>
        ///     True when everything the client offered is offered upstream.
        /// </summary>
        public bool IsExact => KeepsFingerprint && Adjusted.Count == 0;

        /// <summary>
        ///     What the client offered and the mirror does not, when it changes the JA4:
        ///     cipher suites, extensions, signature algorithms, versions. One readable entry each.
        /// </summary>
        public IReadOnlyList<string> LeftOut { get; }

        /// <summary>
        ///     What differs from the client without changing the JA4: groups that are not
        ///     offered, extensions that are sent with another content.
        /// </summary>
        public IReadOnlyList<string> Adjusted { get; }

        /// <summary>
        ///     What the mirror offers although the engine cannot negotiate it, or does not know
        ///     what it commits to. A handshake fails when the server builds on one of these.
        /// </summary>
        public IReadOnlyList<string> Unsupported { get; }

        /// <summary>
        ///     Cipher suites in the order of the client. Each GREASE value is
        ///     <see cref="TlsExtensionTypes.NormalizedGrease" />, here and in the other lists.
        /// </summary>
        public ushort[] CipherSuites { get; }

        public byte[] CompressionMethods { get; }

        /// <summary>
        ///     The versions the engine negotiates, in the order of preference of the client. A
        ///     client without supported_versions offers its legacy version and the ones below.
        ///     The supported_versions extension can list more, when the mirror is exact.
        /// </summary>
        public ushort[] EngineVersions { get; }

        public ushort[] SupportedGroups { get; }

        /// <summary>
        ///     The groups a key share is sent for.
        /// </summary>
        public ushort[] KeyShareGroups { get; }

        public ushort[] SignatureAlgorithms { get; }

        public IReadOnlyList<string> AlpnProtocols { get; }

        /// <summary>
        ///     Extensions in the order of the client.
        /// </summary>
        public MirroredExtension[] Extensions { get; }

        /// <summary>
        ///     True when the client changes the order of its extensions from one connection to
        ///     the next: the mirror then does the same.
        /// </summary>
        public bool ShufflesExtensions => Fingerprint?.ExtensionOrderVaries ?? false;

        /// <summary>
        ///     The mirror of a client fingerprint for the engine that serves every fingerprinted
        ///     connection, made once per policy and kept on the fingerprint.
        /// </summary>
        public static ClientHelloMirror For(TlsClientHelloFingerprint? fingerprint, FingerprintMirrorPolicy policy)
        {
            if (fingerprint == null)
                return NoClientHello;

            return policy == FingerprintMirrorPolicy.Exact
                ? fingerprint.GetOrAddMirror(true, static f => Create(f, BouncyCastleCapabilities.Instance, true))
                : fingerprint.GetOrAddMirror(false, static f => Create(f, BouncyCastleCapabilities.Instance, false));
        }

        /// <summary>
        ///     True for the first caller only, so that what a mirror changes or risks is logged
        ///     once and not at every exchange.
        /// </summary>
        public bool TryMarkGapReported()
        {
            return Interlocked.Exchange(ref _gapReported, 1) == 0;
        }

        public bool HasExtension(ushort type)
        {
            foreach (var extension in Extensions) {
                if (extension.Type == type)
                    return true;
            }

            return false;
        }

        /// <summary>
        ///     Says how this mirror differs from the ClientHello of the client. Empty when it
        ///     does not.
        /// </summary>
        public string DescribeGap()
        {
            if (Fingerprint == null)
                return "The client sent no ClientHello on this connection.";

            var builder = new StringBuilder();

            if (!IsAvailable)
                builder.Append($"Nothing of the ClientHello of the client ({Fingerprint.Ja4}) can be sent upstream.");
            else if (!IsExact)
                builder.Append($"The ClientHello of the client ({Fingerprint.Ja4}) cannot be sent upstream as it is.");

            if (LeftOut.Count > 0)
                builder.Append(" Not offered, which changes the JA4: ").AppendJoin(", ", LeftOut).Append('.');

            if (Adjusted.Count > 0)
                builder.Append(" Adjusted, with the same JA4: ").AppendJoin(", ", Adjusted).Append('.');

            return builder.ToString().TrimStart();
        }

        /// <summary>
        ///     Says what this mirror offers beyond what the engine negotiates. Empty when nothing.
        /// </summary>
        public string DescribeRisk()
        {
            if (Unsupported.Count == 0)
                return string.Empty;

            return new StringBuilder()
                   .Append($"The ClientHello mirrored from the client ({Fingerprint?.Ja4}) offers what fluxzy ")
                   .Append("cannot negotiate or does not know: ")
                   .AppendJoin(", ", Unsupported)
                   .Append('.')
                   .ToString();
        }

        /// <param name="fingerprint">What the client sent</param>
        /// <param name="capabilities">What the engine of the upstream connection negotiates</param>
        /// <param name="exact">
        ///     True to offer everything the client offered. False to leave out what the engine
        ///     cannot negotiate.
        /// </param>
        public static ClientHelloMirror Create(
            TlsClientHelloFingerprint fingerprint, ITlsEngineCapabilities capabilities, bool exact)
        {
            var builder = new Builder(fingerprint, capabilities, exact);

            builder.ReadCompressionMethods();
            builder.ReadCipherSuites();
            builder.ReadVersions();
            builder.ReadGroups();
            builder.ReadSignatureAlgorithms();
            builder.ReadExtensions();

            return new ClientHelloMirror(fingerprint, builder);
        }

        /// <summary>
        ///     True for the two values of the cipher suite list that signal something to the
        ///     server instead of naming a suite it could select (RFC 5746, RFC 7507).
        /// </summary>
        private static bool IsSignallingCipherSuite(ushort value)
        {
            return value is EmptyRenegotiationInfoScsv or FallbackScsv;
        }

        private static bool HasNegotiableCipherSuite(ushort[] cipherSuites)
        {
            foreach (var cipherSuite in cipherSuites) {
                if (cipherSuite != TlsExtensionTypes.NormalizedGrease && !IsSignallingCipherSuite(cipherSuite))
                    return true;
            }

            return false;
        }

        /// <summary>
        ///     Goes through a fingerprint and decides, item by item, what the mirror offers.
        /// </summary>
        private sealed class Builder
        {
            private readonly ITlsEngineCapabilities _capabilities;
            private readonly TlsClientHelloFingerprint _fingerprint;

            public Builder(TlsClientHelloFingerprint fingerprint, ITlsEngineCapabilities capabilities, bool exact)
            {
                _fingerprint = fingerprint;
                _capabilities = capabilities;
                Exact = exact;
            }

            public bool Exact { get; }

            public List<string> LeftOut { get; } = new();

            public List<string> Adjusted { get; } = new();

            public List<string> Unsupported { get; } = new();

            public ushort[] CipherSuites { get; private set; } = Array.Empty<ushort>();

            public byte[] CompressionMethods { get; private set; } = NullCompression;

            public ushort[] EngineVersions { get; private set; } = Array.Empty<ushort>();

            public ushort[] SupportedGroups { get; private set; } = Array.Empty<ushort>();

            public ushort[] KeyShareGroups { get; private set; } = Array.Empty<ushort>();

            public ushort[] SignatureAlgorithms { get; private set; } = Array.Empty<ushort>();

            public List<MirroredExtension> Extensions { get; } = new();

            /// <summary>
            ///     The versions written in supported_versions. Null when they are the ones of the
            ///     engine, which then writes the extension itself.
            /// </summary>
            private ushort[]? WireVersions { get; set; }

            public void ReadCompressionMethods()
            {
                // Every TLS stack dropped compression after CRIME: null is all an engine negotiates.
                var onlyNull = _fingerprint.CompressionMethods.Length == 1 && _fingerprint.CompressionMethods[0] == 0;

                if (onlyNull)
                    return;

                if (Exact) {
                    CompressionMethods = _fingerprint.CompressionMethods.ToArray();
                    Unsupported.Add("the compression methods of the client");

                    return;
                }

                Adjusted.Add("the null compression method is the only one offered");
            }

            public void ReadCipherSuites()
            {
                CipherSuites = Keep(_fingerprint.CipherSuites,
                    static (c, value) => IsSignallingCipherSuite(value) || c.SupportsCipherSuite(value),
                    "cipher suite", LeftOut);
            }

            public void ReadVersions()
            {
                if (!_fingerprint.HasExtension(TlsExtensionTypes.SupportedVersions)) {
                    ReadVersionsFromLegacyVersion();

                    return;
                }

                var unsupported = new List<string>();

                EngineVersions = Filter(_fingerprint.SupportedVersions,
                    static (c, value) => c.SupportsVersion(value), "TLS version", unsupported);

                if (unsupported.Count == 0)
                    return;

                if (Exact) {
                    WireVersions = _fingerprint.SupportedVersions.ToArray();
                    Unsupported.AddRange(unsupported);

                    return;
                }

                LeftOut.AddRange(unsupported);
            }

            /// <summary>
            ///     Without supported_versions the client says its highest version only. How low
            ///     it accepts to go is not on the wire: assume every TLS version below.
            /// </summary>
            private void ReadVersionsFromLegacyVersion()
            {
                var legacyVersion = _fingerprint.LegacyVersion;

                if (!_capabilities.SupportsVersion(legacyVersion)) {
                    LeftOut.Add($"TLS version 0x{legacyVersion:X4}");

                    return;
                }

                var result = new List<ushort>();

                for (var version = legacyVersion; version >= Tls10; version--) {
                    if (_capabilities.SupportsVersion(version))
                        result.Add(version);
                }

                EngineVersions = result.ToArray();
            }

            public void ReadGroups()
            {
                var dropped = new List<string>();

                SupportedGroups = Keep(_fingerprint.SupportedGroups,
                    static (c, value) => c.SupportsGroup(value), "group", dropped);

                foreach (var group in dropped) {
                    Adjusted.Add($"{group} is not offered");
                }

                var keyShareGroups = new List<ushort>(_fingerprint.KeyShareGroups.Length);

                foreach (var group in _fingerprint.KeyShareGroups) {
                    var supported = group == TlsExtensionTypes.NormalizedGrease || _capabilities.SupportsGroup(group);

                    // A key share cannot be made up: the engine has to know the group. It also
                    // only sends one for a group it lists as supported.
                    if (supported && Array.IndexOf(SupportedGroups, group) >= 0) {
                        keyShareGroups.Add(group);

                        continue;
                    }

                    if (Exact || _fingerprint.SupportedGroups.IndexOf(group) < 0)
                        Adjusted.Add($"no key share is sent for group 0x{group:X4}");
                }

                KeyShareGroups = keyShareGroups.ToArray();
            }

            public void ReadSignatureAlgorithms()
            {
                SignatureAlgorithms = Keep(_fingerprint.SignatureAlgorithms,
                    static (c, value) => c.SupportsSignatureScheme(value), "signature algorithm", LeftOut);
            }

            public void ReadExtensions()
            {
                foreach (var type in _fingerprint.Extensions) {
                    if (type == TlsExtensionTypes.NormalizedGrease) {
                        Extensions.Add(new MirroredExtension(type, MirroredExtensionKind.Grease));

                        continue;
                    }

                    // Tied to a session the client holds with someone else: no equivalent upstream.
                    if (type is TlsExtensionTypes.PreSharedKey or TlsExtensionTypes.EarlyData
                        or TlsExtensionTypes.Cookie)
                        continue;

                    if (TryReadExtension(type, out var extension))
                        Extensions.Add(extension);
                }
            }

            private bool TryReadExtension(ushort type, out MirroredExtension extension)
            {
                switch (type) {
                    case TlsExtensionTypes.ServerName:
                    case TlsExtensionTypes.SupportedGroups:
                    case TlsExtensionTypes.SignatureAlgorithms:
                    case TlsExtensionTypes.ApplicationLayerProtocolNegotiation:
                    case TlsExtensionTypes.KeyShare:
                    case TlsExtensionTypes.ExtendedMasterSecret:
                        extension = new MirroredExtension(type, MirroredExtensionKind.Engine);

                        return true;

                    case TlsExtensionTypes.SupportedVersions:
                        extension = ReadSupportedVersionsExtension();

                        return true;

                    case TlsExtensionTypes.EcPointFormats:
                        extension = new MirroredExtension(type, MirroredExtensionKind.Fixed,
                            WriteVector8(_fingerprint.EcPointFormats));

                        return true;

                    case TlsExtensionTypes.SessionTicket:
                        // An empty ticket: the client asks for one and resumes nothing.
                        extension = new MirroredExtension(type, MirroredExtensionKind.Fixed);

                        return true;

                    case TlsExtensionTypes.Padding:
                        extension = new MirroredExtension(type, MirroredExtensionKind.Padding);

                        return true;

                    case TlsExtensionTypes.EncryptedClientHello:
                        extension = new MirroredExtension(type, MirroredExtensionKind.EncryptedClientHello);

                        return true;

                    default:
                        return TryReplayExtension(type, out extension);
                }
            }

            /// <summary>
            ///     An engine writes supported_versions when it offers TLS 1.3, with its own
            ///     versions. The extension is replayed instead when the client sends it for lower
            ///     versions only, or when it lists versions the engine does not have.
            /// </summary>
            private MirroredExtension ReadSupportedVersionsExtension()
            {
                var versions = WireVersions ?? EngineVersions;

                if (WireVersions == null && Array.IndexOf(versions, Tls13) >= 0) {
                    return new MirroredExtension(TlsExtensionTypes.SupportedVersions,
                        MirroredExtensionKind.Engine);
                }

                return new MirroredExtension(TlsExtensionTypes.SupportedVersions,
                    MirroredExtensionKind.Fixed, WriteVersionList(versions));
            }

            /// <summary>
            ///     For an extension whose payload the fingerprint kept as the client sent it.
            /// </summary>
            private bool TryReplayExtension(ushort type, out MirroredExtension extension)
            {
                extension = default;

                var name = DescribeExtension(type);
                var support = _capabilities.GetExtensionSupport(type);

                if (support == TlsExtensionSupport.Unsupported && !Exact) {
                    LeftOut.Add(name);

                    return false;
                }

                if (!_fingerprint.TryGetOpaqueExtension(type, out var payload)) {
                    LeftOut.Add($"{name}, too large to be replayed");

                    return false;
                }

                var bytes = payload.ToArray();

                switch (support) {
                    case TlsExtensionSupport.Unsupported:
                        Unsupported.Add(name);

                        break;

                    case TlsExtensionSupport.Unknown:
                        Unsupported.Add($"{name}, replayed without knowing what it asks for");

                        break;

                    case TlsExtensionSupport.Supported when type == TlsExtensionTypes.CompressCertificate:
                        if (!TryReadCertificateCompression(name, ref bytes))
                            return false;

                        break;

                    case TlsExtensionSupport.Supported when type == TlsExtensionTypes.DelegatedCredential:
                        if (!TryReadDelegatedCredential(name, ref bytes))
                            return false;

                        break;

                    case TlsExtensionSupport.Supported when type == TlsExtensionTypes.TrustAnchors:
                        ReadTrustAnchors(name, ref bytes);

                        break;
                }

                extension = new MirroredExtension(type, MirroredExtensionKind.Fixed, bytes);

                return true;
            }

            /// <summary>
            ///     The client names the certificate authorities it trusts, and the server picks
            ///     its certificate from them. Certificates are validated by fluxzy, with its own
            ///     trust store: an empty list claims nothing.
            /// </summary>
            private void ReadTrustAnchors(string name, ref byte[] payload)
            {
                if (payload.Length <= 2)
                    return;

                if (Exact) {
                    Unsupported.Add($"the trust anchors of the client ({name}), which fluxzy may not trust");

                    return;
                }

                payload = new byte[2];
                Adjusted.Add($"{name} is sent with no trust anchor");
            }

            /// <summary>
            ///     In best effort, keeps the certificate compression algorithms the engine can
            ///     read. When it reads none of them, the extension is sent with the algorithm of
            ///     the engine: the server then compresses in a way the client did not ask for,
            ///     which changes nothing to the certificate.
            /// </summary>
            private bool TryReadCertificateCompression(string name, ref byte[] payload)
            {
                var reader = new TlsVectorReader(payload);

                if (!reader.TryReadVector8(out var algorithms) || algorithms.Length % 2 != 0) {
                    if (Exact) {
                        Unsupported.Add($"{name}, malformed");

                        return true;
                    }

                    LeftOut.Add($"{name}, malformed");

                    return false;
                }

                var engineAlgorithms = _capabilities.CertificateCompressionAlgorithms;
                var kept = new List<byte>(algorithms.Length);
                var dropped = new List<string>();

                for (var i = 0; i < algorithms.Length; i += 2) {
                    var algorithm = BinaryPrimitives.ReadUInt16BigEndian(algorithms.Slice(i));

                    if (Array.IndexOf(engineAlgorithms, algorithm) >= 0) {
                        kept.Add(algorithms[i]);
                        kept.Add(algorithms[i + 1]);

                        continue;
                    }

                    dropped.Add(algorithm.ToString());
                }

                if (dropped.Count == 0)
                    return true;

                if (Exact) {
                    Unsupported.Add($"certificate compression algorithm {string.Join(", ", dropped)}");

                    return true;
                }

                if (kept.Count > 0) {
                    payload = WriteVector8(kept.ToArray());
                    Adjusted.Add($"{name} is sent without algorithm {string.Join(", ", dropped)}");

                    return true;
                }

                if (engineAlgorithms.Length == 0) {
                    LeftOut.Add(name);

                    return false;
                }

                var substitute = engineAlgorithms[0];

                payload = WriteVector8(new[] { (byte) (substitute >> 8), (byte) substitute });
                Adjusted.Add($"{name} is sent with algorithm {substitute} instead of {string.Join(", ", dropped)}");

                return true;
            }

            /// <summary>
            ///     The client lists the signature schemes it accepts from the key of a delegated
            ///     credential, and the server signs the handshake with one of them. In best
            ///     effort, the list keeps the schemes the engine can verify.
            /// </summary>
            private bool TryReadDelegatedCredential(string name, ref byte[] payload)
            {
                var reader = new TlsVectorReader(payload);

                if (!reader.TryReadVector16(out var schemes) || schemes.IsEmpty || schemes.Length % 2 != 0) {
                    if (Exact) {
                        Unsupported.Add($"{name}, malformed");

                        return true;
                    }

                    LeftOut.Add($"{name}, malformed");

                    return false;
                }

                var kept = new List<byte>(schemes.Length);
                var dropped = new List<string>();

                for (var i = 0; i < schemes.Length; i += 2) {
                    var scheme = BinaryPrimitives.ReadUInt16BigEndian(schemes.Slice(i));

                    if (_capabilities.SupportsSignatureScheme(scheme)) {
                        kept.Add(schemes[i]);
                        kept.Add(schemes[i + 1]);

                        continue;
                    }

                    dropped.Add($"0x{scheme:X4}");
                }

                if (dropped.Count == 0)
                    return true;

                if (Exact) {
                    Unsupported.Add($"delegated credential signature algorithm {string.Join(", ", dropped)}");

                    return true;
                }

                if (kept.Count == 0) {
                    LeftOut.Add(name);

                    return false;
                }

                payload = WriteVector16(kept.ToArray());
                Adjusted.Add($"{name} is sent without signature algorithm {string.Join(", ", dropped)}");

                return true;
            }

            /// <summary>
            ///     Returns the values to offer. One the engine does not support is offered when
            ///     the mirror is exact, and described in <paramref name="notOffered" /> otherwise.
            /// </summary>
            private ushort[] Keep(
                ReadOnlySpan<ushort> values, Func<ITlsEngineCapabilities, ushort, bool> isSupported,
                string label, List<string> notOffered)
            {
                if (!Exact)
                    return Filter(values, isSupported, label, notOffered);

                Filter(values, isSupported, label, Unsupported);

                return values.ToArray();
            }

            private ushort[] Filter(
                ReadOnlySpan<ushort> values, Func<ITlsEngineCapabilities, ushort, bool> isSupported,
                string label, List<string> unsupported)
            {
                var result = new List<ushort>(values.Length);

                foreach (var value in values) {
                    if (value == TlsExtensionTypes.NormalizedGrease || isSupported(_capabilities, value)) {
                        result.Add(value);

                        continue;
                    }

                    unsupported.Add($"{label} 0x{value:X4}");
                }

                return result.ToArray();
            }
        }

        private static byte[] WriteVector8(ReadOnlySpan<byte> content)
        {
            var result = new byte[1 + content.Length];

            result[0] = (byte) content.Length;
            content.CopyTo(result.AsSpan(1));

            return result;
        }

        private static byte[] WriteVector16(ReadOnlySpan<byte> content)
        {
            var result = new byte[2 + content.Length];

            BinaryPrimitives.WriteUInt16BigEndian(result, (ushort) content.Length);
            content.CopyTo(result.AsSpan(2));

            return result;
        }

        private static byte[] WriteVersionList(ushort[] versions)
        {
            var result = new byte[1 + versions.Length * 2];

            result[0] = (byte) (versions.Length * 2);

            for (var i = 0; i < versions.Length; i++) {
                BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(1 + i * 2), versions[i]);
            }

            return result;
        }

        private static string DescribeExtension(ushort type)
        {
            var name = type switch {
                1 => "max_fragment_length",
                5 => "status_request",
                15 => "heartbeat",
                17 => "status_request_v2",
                18 => "signed_certificate_timestamp",
                22 => "encrypt_then_mac",
                TlsExtensionTypes.CompressCertificate => "compress_certificate",
                TlsExtensionTypes.RecordSizeLimit => "record_size_limit",
                TlsExtensionTypes.DelegatedCredential => "delegated_credential",
                45 => "psk_key_exchange_modes",
                49 => "post_handshake_auth",
                50 => "signature_algorithms_cert",
                TlsExtensionTypes.TrustAnchors => "trust_anchors",
                13172 => "next_protocol_negotiation",
                17513 or 17613 => "application_settings",
                TlsExtensionTypes.EncryptedClientHello => "encrypted_client_hello",
                TlsExtensionTypes.RenegotiationInfo => "renegotiation_info",
                _ => null
            };

            return name == null ? $"extension {type}" : $"extension {type} ({name})";
        }
    }
}
