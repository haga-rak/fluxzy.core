// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using Fluxzy.Clients.Ssl.Mirror;
using Org.BouncyCastle.Tls;

namespace Fluxzy.Clients.Ssl.BouncyCastle
{
    /// <summary>
    ///     What the BouncyCastle engine of fluxzy can negotiate as a client.
    /// </summary>
    internal sealed class BouncyCastleCapabilities : ITlsEngineCapabilities
    {
        private const ushort Tls10 = 0x0301;
        private const ushort Tls13 = 0x0304;

        private const ushort Zlib = 1;
        private const ushort Brotli = 2;
        private const ushort Zstd = 3;

        /// <summary>
        ///     Extensions the client handles whatever the server answers.
        /// </summary>
        private static readonly HashSet<ushort> SupportedExtensions = new() {
            1, // max_fragment_length
            5, // status_request
            17, // status_request_v2
            18, // signed_certificate_timestamp
            22, // encrypt_then_mac
            27, // compress_certificate
            28, // record_size_limit: what is sent fits the limit of the server
            34, // delegated_credential: the credential is verified, then the handshake with its key
            45, // psk_key_exchange_modes
            50, // signature_algorithms_cert
            (ushort) ConstBuffers.ExtensionTypeAlps,
            (ushort) ConstBuffers.ExtensionTypeAlpsNew,
            0xCA34, // trust_anchors
            0xFF01 // renegotiation_info
        };

        /// <summary>
        ///     Extensions that commit the client to something the engine does not do once the
        ///     server takes them up.
        /// </summary>
        private static readonly HashSet<ushort> UnsupportedExtensions = new() {
            9, // cert_type: the server may answer with another kind of certificate
            15, // heartbeat: heartbeat requests are not answered
            19, // client_certificate_type
            20, // server_certificate_type
            49, // post_handshake_auth: a certificate request after the handshake is refused
            13172, // next_protocol_negotiation: the client owes the server one more message
            30032 // channel_id: same
        };

        private static readonly Lazy<bool> ReadsZlib = new(() => CanDecode(Zlib));

        private readonly FluxzyCrypto _crypto = new();

        private BouncyCastleCapabilities()
        {
        }

        public static BouncyCastleCapabilities Instance { get; } = new();

        public bool SupportsVersion(ushort version)
        {
            return version is >= Tls10 and <= Tls13;
        }

        public bool SupportsCipherSuite(ushort cipherSuite)
        {
            // The key exchanges the default client of the engine is set up for: TLS 1.3 (no key
            // exchange in the suite), and RSA, DHE or ECDHE with a certificate. No PSK, no SRP,
            // no anonymous or static Diffie-Hellman.
            switch (TlsUtilities.GetKeyExchangeAlgorithm(cipherSuite)) {
                case KeyExchangeAlgorithm.NULL:
                    if (!ProtocolVersion.TLSv13.Equals(TlsUtilities.GetMinimumVersion(cipherSuite)))
                        return false;

                    break;

                case KeyExchangeAlgorithm.RSA:
                case KeyExchangeAlgorithm.DHE_RSA:
                case KeyExchangeAlgorithm.DHE_DSS:
                case KeyExchangeAlgorithm.ECDHE_RSA:
                case KeyExchangeAlgorithm.ECDHE_ECDSA:
                    break;

                default:
                    return false;
            }

            return TlsUtilities.IsSupportedCipherSuite(_crypto, cipherSuite);
        }

        public bool SupportsGroup(ushort group)
        {
            return !NamedGroup.RefersToGrease(group) && _crypto.HasNamedGroup(group);
        }

        public bool SupportsSignatureScheme(ushort signatureScheme)
        {
            return _crypto.HasSignatureScheme(signatureScheme);
        }

        public ushort[] CertificateCompressionAlgorithms
        {
            get
            {
                var result = new List<ushort>(3) { Brotli };

                if (ReadsZlib.Value)
                    result.Add(Zlib);

                // A decoder the host application may plug in.
                if (CompressedCertificateHelper.ZstdDecoder != null)
                    result.Add(Zstd);

                return result.ToArray();
            }
        }

        public TlsExtensionSupport GetExtensionSupport(ushort type)
        {
            if (SupportedExtensions.Contains(type))
                return TlsExtensionSupport.Supported;

            return UnsupportedExtensions.Contains(type)
                ? TlsExtensionSupport.Unsupported
                : TlsExtensionSupport.Unknown;
        }

        /// <summary>
        ///     Asks the engine itself, with an empty certificate message: whether it reads an
        ///     algorithm depends on how it was built.
        /// </summary>
        private static bool CanDecode(ushort algorithm)
        {
            // An empty zlib stream.
            byte[] compressed = { 0x78, 0x9C, 0x03, 0x00, 0x00, 0x00, 0x00, 0x01 };

            using var message = new MemoryStream();

            TlsUtilities.WriteUint16(algorithm, message);
            TlsUtilities.WriteUint24(0, message);
            TlsUtilities.WriteOpaque24(compressed, message);
            message.Position = 0;

            try {
                using var _ = CompressedCertificateHelper.Decode(message);

                return true;
            }
            catch (Exception) {
                return false;
            }
        }
    }
}
