// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Linq;
using Fluxzy.Clients.Ssl.BouncyCastle;
using Fluxzy.Clients.Ssl.Mirror;
using Fluxzy.Core.ClientHello;
using Fluxzy.Tests.UnitTests.ClientHello;
using Xunit;
using static Fluxzy.Tests.UnitTests.ClientHello.ClientHelloBytes;

namespace Fluxzy.Tests.UnitTests.Mirror
{
    /// <summary>
    ///     What a mirror offers, leaves out and reports, for a given client and a given engine.
    /// </summary>
    public class ClientHelloMirrorTests
    {
        private const ushort Grease = TlsExtensionTypes.NormalizedGrease;

        private static readonly ushort[] Ciphers = { 0x1301, 0x1302, 0xC02F, 0xC030 };

        /// <summary>
        ///     A TLS 1.3 client with GREASE in every list, close to what a browser sends.
        /// </summary>
        private static TlsClientHelloFingerprint Browser(params byte[][] extraExtensions)
        {
            return TlsClientHelloFingerprintTests.Create(Handshake(Body(
                Concat(
                    Extension(0x3A3A),
                    ServerName("example.com"),
                    Extension(23),
                    Extension(0xFF01, 0x00),
                    SupportedGroups(0x4A4A, 0x11EC, 0x001D, 0x0017),
                    EcPointFormats(0x00),
                    Extension(35),
                    Alpn("h2", "http/1.1"),
                    Extension(5, 0x01, 0x00, 0x00, 0x00, 0x00),
                    SignatureAlgorithms(0x0403, 0x0804, 0x0401),
                    KeyShare(0x22, (0x4A4A, 1), (0x11EC, 1216), (0x001D, 32)),
                    Extension(45, 0x01, 0x01),
                    SupportedVersions(0x6A6A, 0x0304, 0x0303),
                    Concat(extraExtensions),
                    Extension(0x8A8A, 0x00)),
                new ushort[] { 0x2A2A }.Concat(Ciphers).ToArray())));
        }

        private static ClientHelloMirror Mirror(
            TlsClientHelloFingerprint fingerprint, FakeTlsEngine? engine = null, bool exact = false)
        {
            return ClientHelloMirror.Create(fingerprint, engine ?? new FakeTlsEngine(), exact);
        }

        private static ushort[] ExtensionTypes(ClientHelloMirror mirror)
        {
            return mirror.Extensions.Select(e => e.Type).ToArray();
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Everything_Is_Offered_In_The_Order_Of_The_Client_When_The_Engine_Has_It_All(bool exact)
        {
            var fingerprint = Browser();
            var mirror = Mirror(fingerprint, exact: exact);

            Assert.True(mirror.IsAvailable);
            Assert.True(mirror.KeepsFingerprint);
            Assert.True(mirror.IsExact);
            Assert.Empty(mirror.LeftOut);
            Assert.Empty(mirror.Adjusted);
            Assert.Empty(mirror.Unsupported);
            Assert.Equal(string.Empty, mirror.DescribeGap());
            Assert.Equal(string.Empty, mirror.DescribeRisk());

            Assert.Same(fingerprint, mirror.Fingerprint);
            Assert.Equal(fingerprint.CipherSuites.ToArray(), mirror.CipherSuites);
            Assert.Equal(new byte[] { 0 }, mirror.CompressionMethods);
            Assert.Equal(fingerprint.Extensions.ToArray(), ExtensionTypes(mirror));
            Assert.Equal(fingerprint.SupportedGroups.ToArray(), mirror.SupportedGroups);
            Assert.Equal(fingerprint.KeyShareGroups.ToArray(), mirror.KeyShareGroups);
            Assert.Equal(fingerprint.SignatureAlgorithms.ToArray(), mirror.SignatureAlgorithms);
            Assert.Equal(fingerprint.SupportedVersions.ToArray(), mirror.EngineVersions);
            Assert.Equal(new[] { "h2", "http/1.1" }, mirror.AlpnProtocols);
        }

        [Fact]
        public void Each_Extension_Gets_Its_Content_From_The_Right_Place()
        {
            var mirror = Mirror(Browser(Extension(21, new byte[12]), Extension(0xFE0D, new byte[40])));

            MirroredExtensionKind KindOf(ushort type) => mirror.Extensions.First(e => e.Type == type).Kind;

            Assert.Equal(2, mirror.Extensions.Count(e => e.Kind == MirroredExtensionKind.Grease));
            Assert.Equal(MirroredExtensionKind.Grease, mirror.Extensions.First().Kind);
            Assert.Equal(MirroredExtensionKind.Grease, mirror.Extensions.Last().Kind);

            foreach (var type in new ushort[] { 0, 10, 13, 16, 23, 43, 51 }) {
                Assert.Equal(MirroredExtensionKind.Engine, KindOf(type));
            }

            foreach (var type in new ushort[] { 5, 11, 35, 45, 0xFF01 }) {
                Assert.Equal(MirroredExtensionKind.Fixed, KindOf(type));
            }

            Assert.Equal(MirroredExtensionKind.Padding, KindOf(21));
            Assert.Equal(MirroredExtensionKind.EncryptedClientHello, KindOf(0xFE0D));

            Assert.Equal(new byte[] { 0x01, 0x00, 0x00, 0x00, 0x00 }, mirror.Extensions.First(e => e.Type == 5).Payload);
            Assert.Equal(new byte[] { 0x01, 0x00 }, mirror.Extensions.First(e => e.Type == 11).Payload);
            Assert.Equal(new byte[] { 0x01, 0x01 }, mirror.Extensions.First(e => e.Type == 45).Payload);
            Assert.Empty(mirror.Extensions.First(e => e.Type == 35).Payload);
        }

        [Fact]
        public void A_Ticket_Is_Asked_For_But_Never_Replayed()
        {
            var fingerprint = TlsClientHelloFingerprintTests.Create(Hello(
                SupportedVersions(0x0304), Extension(35, new byte[120])));

            var ticket = Mirror(fingerprint).Extensions.Single(e => e.Type == 35);

            Assert.Equal(MirroredExtensionKind.Fixed, ticket.Kind);
            Assert.Empty(ticket.Payload);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void A_Resumption_Offer_Is_Not_Carried_Over_And_Does_Not_Count(bool exact)
        {
            var mirror = Mirror(Browser(Extension(42), Extension(44, new byte[8]), Extension(41, new byte[60])),
                exact: exact);

            Assert.DoesNotContain((ushort) 41, ExtensionTypes(mirror));
            Assert.DoesNotContain((ushort) 42, ExtensionTypes(mirror));
            Assert.DoesNotContain((ushort) 44, ExtensionTypes(mirror));
            Assert.True(mirror.IsExact);
        }

        [Fact]
        public void BestEffort_Leaves_Out_What_The_Engine_Cannot_Negotiate()
        {
            var engine = new FakeTlsEngine {
                MissingCipherSuites = { 0xC030 },
                MissingSignatureSchemes = { 0x0804 },
                MissingGroups = { 0x11EC },
                Extensions = { [49] = TlsExtensionSupport.Unsupported }
            };

            var mirror = Mirror(Browser(Extension(49)), engine);

            Assert.True(mirror.IsAvailable);
            Assert.False(mirror.KeepsFingerprint);
            Assert.False(mirror.IsExact);
            Assert.Empty(mirror.Unsupported);

            Assert.Equal(new ushort[] { Grease, 0x1301, 0x1302, 0xC02F }, mirror.CipherSuites);
            Assert.Equal(new ushort[] { 0x0403, 0x0401 }, mirror.SignatureAlgorithms);
            Assert.Equal(new ushort[] { Grease, 0x001D, 0x0017 }, mirror.SupportedGroups);
            Assert.Equal(new ushort[] { Grease, 0x001D }, mirror.KeyShareGroups);
            Assert.DoesNotContain((ushort) 49, ExtensionTypes(mirror));

            Assert.Equal(
                new[] { "cipher suite 0xC030", "signature algorithm 0x0804", "extension 49 (post_handshake_auth)" },
                mirror.LeftOut);

            // A group is not part of JA4.
            Assert.Equal(new[] { "group 0x11EC is not offered" }, mirror.Adjusted);

            Assert.Contains("which changes the JA4: cipher suite 0xC030,", mirror.DescribeGap());
            Assert.Contains("with the same JA4: group 0x11EC is not offered.", mirror.DescribeGap());
            Assert.Contains(mirror.Fingerprint!.Ja4, mirror.DescribeGap());
        }

        [Fact]
        public void Exact_Offers_What_The_Engine_Cannot_Negotiate_And_Says_So()
        {
            var engine = new FakeTlsEngine {
                MissingCipherSuites = { 0xC030 },
                MissingSignatureSchemes = { 0x0804 },
                MissingGroups = { 0x11EC },
                Extensions = { [49] = TlsExtensionSupport.Unsupported }
            };

            var fingerprint = Browser(Extension(49));
            var mirror = Mirror(fingerprint, engine, true);

            Assert.True(mirror.KeepsFingerprint);
            Assert.Empty(mirror.LeftOut);

            Assert.Equal(fingerprint.CipherSuites.ToArray(), mirror.CipherSuites);
            Assert.Equal(fingerprint.SignatureAlgorithms.ToArray(), mirror.SignatureAlgorithms);
            Assert.Equal(fingerprint.SupportedGroups.ToArray(), mirror.SupportedGroups);
            Assert.Equal(fingerprint.Extensions.ToArray(), ExtensionTypes(mirror));
            Assert.Empty(mirror.Extensions.First(e => e.Type == 49).Payload!);

            Assert.Equal(
                new[] {
                    "cipher suite 0xC030", "group 0x11EC", "signature algorithm 0x0804",
                    "extension 49 (post_handshake_auth)"
                },
                mirror.Unsupported);

            // A key share cannot be made for a group the engine does not have.
            Assert.Equal(new ushort[] { Grease, 0x001D }, mirror.KeyShareGroups);
            Assert.Equal(new[] { "no key share is sent for group 0x11EC" }, mirror.Adjusted);
            Assert.False(mirror.IsExact);

            Assert.Contains("cipher suite 0xC030, group 0x11EC", mirror.DescribeRisk());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void An_Extension_The_Engine_Does_Not_Know_Is_Replayed(bool exact)
        {
            var engine = new FakeTlsEngine { Extensions = { [4832] = TlsExtensionSupport.Unknown } };
            var mirror = Mirror(Browser(Extension(4832, 0x00, 0x00)), engine, exact);

            Assert.True(mirror.KeepsFingerprint);
            Assert.True(mirror.IsExact);
            Assert.Equal(new byte[] { 0x00, 0x00 }, mirror.Extensions.Single(e => e.Type == 4832).Payload);
            Assert.Equal(new[] { "extension 4832, replayed without knowing what it asks for" }, mirror.Unsupported);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void An_Extension_Too_Large_To_Be_Kept_Cannot_Be_Replayed(bool exact)
        {
            var mirror = Mirror(
                Browser(Extension(4832, new byte[TlsExtensionTypes.MaxOpaquePayloadLength + 1])), exact: exact);

            Assert.False(mirror.KeepsFingerprint);
            Assert.DoesNotContain((ushort) 4832, ExtensionTypes(mirror));
            Assert.Equal(new[] { "extension 4832, too large to be replayed" }, mirror.LeftOut);
        }

        [Fact]
        public void The_Signalling_Cipher_Suites_Are_Kept_Whatever_The_Engine()
        {
            var fingerprint = TlsClientHelloFingerprintTests.Create(Handshake(Body(
                Concat(SupportedVersions(0x0303)), new ushort[] { 0xC02F, 0x00FF, 0x5600 })));

            var mirror = Mirror(fingerprint);

            Assert.Equal(new ushort[] { 0xC02F, 0x00FF, 0x5600 }, mirror.CipherSuites);
            Assert.True(mirror.IsExact);
        }

        [Fact]
        public void BestEffort_Has_Nothing_To_Send_Without_A_Cipher_Suite_The_Engine_Has()
        {
            var engine = new FakeTlsEngine { MissingCipherSuites = { 0x1301, 0x1302, 0xC02F, 0xC030 } };

            var bestEffort = Mirror(Browser(), engine);

            Assert.False(bestEffort.IsAvailable);
            Assert.False(bestEffort.KeepsFingerprint);
            Assert.StartsWith("Nothing of the ClientHello of the client", bestEffort.DescribeGap());

            // An exact mirror sends them anyway: the handshake tells.
            Assert.True(Mirror(Browser(), engine, true).IsAvailable);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Nothing_Can_Be_Sent_Without_A_Version_The_Engine_Has(bool exact)
        {
            var fingerprint = TlsClientHelloFingerprintTests.Create(Handshake(Body(
                Concat(SupportedVersions(0x7F1C, 0x7F1B)))));

            var mirror = Mirror(fingerprint, exact: exact);

            Assert.False(mirror.IsAvailable);
            Assert.False(mirror.KeepsFingerprint);
        }

        [Fact]
        public void A_Version_The_Engine_Lacks_Is_Left_Out_Or_Replayed()
        {
            var fingerprint = TlsClientHelloFingerprintTests.Create(Handshake(Body(
                Concat(SupportedVersions(0x0304, 0x0303, 0x0300)))));

            var bestEffort = Mirror(fingerprint);

            Assert.Equal(new ushort[] { 0x0304, 0x0303 }, bestEffort.EngineVersions);
            Assert.Equal(new[] { "TLS version 0x0300" }, bestEffort.LeftOut);
            Assert.Equal(MirroredExtensionKind.Engine, bestEffort.Extensions.Single().Kind);

            var exact = Mirror(fingerprint, exact: true);

            Assert.Equal(new ushort[] { 0x0304, 0x0303 }, exact.EngineVersions);
            Assert.Equal(new[] { "TLS version 0x0300" }, exact.Unsupported);
            Assert.Equal(MirroredExtensionKind.Fixed, exact.Extensions.Single().Kind);
            Assert.Equal(new byte[] { 0x06, 0x03, 0x04, 0x03, 0x03, 0x03, 0x00 }, exact.Extensions.Single().Payload);
        }

        [Fact]
        public void Supported_Versions_Without_Tls13_Is_Replayed_Since_No_Engine_Writes_It()
        {
            var fingerprint = TlsClientHelloFingerprintTests.Create(Handshake(Body(
                Concat(SupportedVersions(0x0303, 0x0302)))));

            var extension = Mirror(fingerprint).Extensions.Single();

            Assert.Equal(MirroredExtensionKind.Fixed, extension.Kind);
            Assert.Equal(new byte[] { 0x04, 0x03, 0x03, 0x03, 0x02 }, extension.Payload);
        }

        [Fact]
        public void Without_Supported_Versions_The_Legacy_Version_And_The_Ones_Below_Are_Offered()
        {
            var fingerprint = TlsClientHelloFingerprintTests.Create(Handshake(Body(
                Concat(ServerName("example.com")), legacyVersion: 0x0303)));

            var mirror = Mirror(fingerprint);

            Assert.Equal(new ushort[] { 0x0303, 0x0302, 0x0301 }, mirror.EngineVersions);
            Assert.True(mirror.IsExact);
        }

        [Fact]
        public void A_Legacy_Version_The_Engine_Lacks_Leaves_Nothing_To_Send()
        {
            var fingerprint = TlsClientHelloFingerprintTests.Create(Handshake(Body(null, legacyVersion: 0x0300)));
            var mirror = Mirror(fingerprint);

            Assert.False(mirror.IsAvailable);
            Assert.Equal(new[] { "TLS version 0x0300" }, mirror.LeftOut);
        }

        [Fact]
        public void A_Compression_Method_Is_Only_Offered_By_An_Exact_Mirror()
        {
            var fingerprint = TlsClientHelloFingerprintTests.Create(Handshake(Body(
                Concat(SupportedVersions(0x0303)), compressionMethods: new byte[] { 0x01, 0x00 })));

            var bestEffort = Mirror(fingerprint);

            Assert.Equal(new byte[] { 0x00 }, bestEffort.CompressionMethods);
            Assert.True(bestEffort.KeepsFingerprint);
            Assert.Single(bestEffort.Adjusted);

            var exact = Mirror(fingerprint, exact: true);

            Assert.Equal(new byte[] { 0x01, 0x00 }, exact.CompressionMethods);
            Assert.Equal(new[] { "the compression methods of the client" }, exact.Unsupported);
            Assert.True(exact.IsExact);
        }

        [Theory]
        [InlineData(new ushort[] { 1, 2, 3 }, new byte[] { 0x06, 0, 1, 0, 2, 0, 3 }, null)]
        [InlineData(new ushort[] { 2 }, new byte[] { 0x02, 0, 2 }, "is sent without algorithm 1, 3")]
        [InlineData(new ushort[] { 2, 3 }, new byte[] { 0x04, 0, 2, 0, 3 }, "is sent without algorithm 1")]
        public void BestEffort_Keeps_The_Certificate_Compression_The_Engine_Reads(
            ushort[] engineAlgorithms, byte[] expectedPayload, string? expectedNote)
        {
            var engine = new FakeTlsEngine { CertificateCompressionAlgorithms = engineAlgorithms };
            var mirror = Mirror(Browser(Extension(27, 0x06, 0, 1, 0, 2, 0, 3)), engine);

            Assert.Equal(expectedPayload, mirror.Extensions.Single(e => e.Type == 27).Payload);
            Assert.True(mirror.KeepsFingerprint);

            if (expectedNote == null) {
                Assert.Empty(mirror.Adjusted);

                return;
            }

            Assert.Equal(new[] { "extension 27 (compress_certificate) " + expectedNote }, mirror.Adjusted);
        }

        [Fact]
        public void BestEffort_Offers_The_Compression_Of_The_Engine_When_It_Reads_None_Of_The_Client()
        {
            var engine = new FakeTlsEngine { CertificateCompressionAlgorithms = new ushort[] { 2 } };
            var mirror = Mirror(Browser(Extension(27, 0x02, 0, 1)), engine);

            Assert.Equal(new byte[] { 0x02, 0, 2 }, mirror.Extensions.Single(e => e.Type == 27).Payload);
            Assert.True(mirror.KeepsFingerprint);
            Assert.Equal(
                new[] { "extension 27 (compress_certificate) is sent with algorithm 2 instead of 1" },
                mirror.Adjusted);
        }

        [Fact]
        public void BestEffort_Drops_Certificate_Compression_When_The_Engine_Reads_Nothing()
        {
            var engine = new FakeTlsEngine { CertificateCompressionAlgorithms = Array.Empty<ushort>() };
            var mirror = Mirror(Browser(Extension(27, 0x02, 0, 1)), engine);

            Assert.DoesNotContain((ushort) 27, ExtensionTypes(mirror));
            Assert.Equal(new[] { "extension 27 (compress_certificate)" }, mirror.LeftOut);
        }

        [Fact]
        public void Exact_Replays_Certificate_Compression_As_It_Is()
        {
            var engine = new FakeTlsEngine { CertificateCompressionAlgorithms = new ushort[] { 2 } };
            var mirror = Mirror(Browser(Extension(27, 0x06, 0, 1, 0, 2, 0, 3)), engine, true);

            Assert.Equal(new byte[] { 0x06, 0, 1, 0, 2, 0, 3 }, mirror.Extensions.Single(e => e.Type == 27).Payload);
            Assert.Equal(new[] { "certificate compression algorithm 1, 3" }, mirror.Unsupported);
            Assert.True(mirror.IsExact);
        }

        [Theory]
        [InlineData(new ushort[0], new byte[] { 0, 6, 4, 3, 5, 3, 2, 3 }, null)]
        [InlineData(new ushort[] { 0x0203 }, new byte[] { 0, 4, 4, 3, 5, 3 }, "is sent without signature algorithm 0x0203")]
        [InlineData(new ushort[] { 0x0403, 0x0203 }, new byte[] { 0, 2, 5, 3 },
            "is sent without signature algorithm 0x0403, 0x0203")]
        public void BestEffort_Keeps_The_Delegated_Credential_Schemes_The_Engine_Verifies(
            ushort[] missingSchemes, byte[] expectedPayload, string? expectedNote)
        {
            var engine = new FakeTlsEngine();

            engine.MissingSignatureSchemes.UnionWith(missingSchemes);

            var mirror = Mirror(Browser(Extension(34, 0, 6, 4, 3, 5, 3, 2, 3)), engine);

            Assert.Equal(expectedPayload, mirror.Extensions.Single(e => e.Type == 34).Payload);

            if (expectedNote == null) {
                Assert.Empty(mirror.Adjusted);

                return;
            }

            Assert.Equal(new[] { "extension 34 (delegated_credential) " + expectedNote }, mirror.Adjusted);
        }

        [Fact]
        public void BestEffort_Drops_Delegated_Credential_When_The_Engine_Verifies_None_Of_Its_Schemes()
        {
            var engine = new FakeTlsEngine { MissingSignatureSchemes = { 0x0807 } };
            var mirror = Mirror(Browser(Extension(34, 0, 2, 8, 7)), engine);

            Assert.DoesNotContain((ushort) 34, ExtensionTypes(mirror));
            Assert.Equal(new[] { "extension 34 (delegated_credential)" }, mirror.LeftOut);
        }

        [Fact]
        public void Exact_Replays_Delegated_Credential_As_It_Is()
        {
            var engine = new FakeTlsEngine { MissingSignatureSchemes = { 0x0807 } };
            var mirror = Mirror(Browser(Extension(34, 0, 4, 5, 3, 8, 7)), engine, true);

            Assert.Equal(new byte[] { 0, 4, 5, 3, 8, 7 }, mirror.Extensions.Single(e => e.Type == 34).Payload);
            Assert.Equal(new[] { "delegated credential signature algorithm 0x0807" }, mirror.Unsupported);
            Assert.True(mirror.IsExact);
        }

        [Theory]
        [InlineData(new byte[] { 0, 0 })]
        [InlineData(new byte[] { 0, 3, 4, 3, 5 })]
        [InlineData(new byte[] { 0, 4, 4, 3 })]
        public void A_Malformed_Delegated_Credential_Is_Left_Out_Unless_The_Mirror_Is_Exact(byte[] payload)
        {
            var fingerprint = Browser(Extension(34, payload));

            var bestEffort = Mirror(fingerprint);
            var exact = Mirror(fingerprint, exact: true);

            Assert.DoesNotContain((ushort) 34, ExtensionTypes(bestEffort));
            Assert.Equal(new[] { "extension 34 (delegated_credential), malformed" }, bestEffort.LeftOut);

            Assert.Equal(payload, exact.Extensions.Single(e => e.Type == 34).Payload);
            Assert.Equal(new[] { "extension 34 (delegated_credential), malformed" }, exact.Unsupported);
        }

        /// <summary>
        ///     What the mirror relies on from the engine of fluxzy. An engine that loses one of
        ///     these makes best effort leave it out, which changes the JA4 of Firefox.
        /// </summary>
        [Fact]
        public void The_Engine_Of_Fluxzy_Honours_What_Browsers_Offer()
        {
            var engine = BouncyCastleCapabilities.Instance;

            Assert.Equal(TlsExtensionSupport.Supported, engine.GetExtensionSupport(28));
            Assert.Equal(TlsExtensionSupport.Supported, engine.GetExtensionSupport(34));
            Assert.Equal(TlsExtensionSupport.Unsupported, engine.GetExtensionSupport(49));

            // brotli and zlib: zstd needs a decoder fluxzy does not bring.
            Assert.Contains((ushort) 1, engine.CertificateCompressionAlgorithms);
            Assert.Contains((ushort) 2, engine.CertificateCompressionAlgorithms);
        }

        [Fact]
        public void Trust_Anchors_Are_Emptied_Unless_The_Mirror_Is_Exact()
        {
            var anchors = new byte[] { 0x00, 0x06, 0x05, 0x82, 0xDF, 0x13, 0x02, 0x01 };
            var fingerprint = Browser(Extension(TlsExtensionTypes.TrustAnchors, anchors));

            var bestEffort = Mirror(fingerprint);

            Assert.Equal(new byte[] { 0x00, 0x00 },
                bestEffort.Extensions.Single(e => e.Type == TlsExtensionTypes.TrustAnchors).Payload);

            Assert.True(bestEffort.KeepsFingerprint);
            Assert.Equal(new[] { "extension 51764 (trust_anchors) is sent with no trust anchor" }, bestEffort.Adjusted);

            var exact = Mirror(fingerprint, exact: true);

            Assert.Equal(anchors, exact.Extensions.Single(e => e.Type == TlsExtensionTypes.TrustAnchors).Payload);
            Assert.Single(exact.Unsupported);
            Assert.True(exact.IsExact);
        }

        [Fact]
        public void An_Empty_Trust_Anchor_List_Is_Replayed_Without_A_Note()
        {
            var mirror = Mirror(Browser(Extension(TlsExtensionTypes.TrustAnchors, 0x00, 0x00)));

            Assert.True(mirror.IsExact);
            Assert.Empty(mirror.Unsupported);
        }

        [Fact]
        public void No_ClientHello_Leaves_Nothing_To_Send()
        {
            var mirror = ClientHelloMirror.For(null, FingerprintMirrorPolicy.BestEffort);

            Assert.Same(ClientHelloMirror.NoClientHello, mirror);
            Assert.Same(mirror, ClientHelloMirror.For(null, FingerprintMirrorPolicy.Exact));
            Assert.Null(mirror.Fingerprint);
            Assert.False(mirror.IsAvailable);
            Assert.False(mirror.KeepsFingerprint);
            Assert.False(mirror.ShufflesExtensions);
            Assert.Equal("The client sent no ClientHello on this connection.", mirror.DescribeGap());
        }

        [Fact]
        public void A_Fingerprint_Has_One_Mirror_Per_Policy()
        {
            var fingerprint = Browser(Extension(49));

            var bestEffort = ClientHelloMirror.For(fingerprint, FingerprintMirrorPolicy.BestEffort);
            var exact = ClientHelloMirror.For(fingerprint, FingerprintMirrorPolicy.Exact);

            Assert.Same(bestEffort, ClientHelloMirror.For(fingerprint, FingerprintMirrorPolicy.BestEffort));
            Assert.Same(exact, ClientHelloMirror.For(fingerprint, FingerprintMirrorPolicy.Exact));
            Assert.NotSame(bestEffort, exact);

            Assert.False(bestEffort.HasExtension(49));
            Assert.True(exact.HasExtension(49));
        }

        [Fact]
        public void The_Gap_Of_A_Mirror_Is_Reported_Once()
        {
            var mirror = Mirror(Browser());

            Assert.True(mirror.TryMarkGapReported());
            Assert.False(mirror.TryMarkGapReported());
        }

        [Fact]
        public void The_Mirror_Shuffles_When_The_Client_Does()
        {
            var fingerprint = Browser();
            var mirror = Mirror(fingerprint);

            Assert.False(mirror.ShufflesExtensions);

            fingerprint.MarkExtensionOrderVaries();

            Assert.True(mirror.ShufflesExtensions);
        }

        /// <summary>
        ///     What the engine of fluxzy makes of each captured client, in best effort. The JA4
        ///     is kept when nothing is left out.
        /// </summary>
        public static TheoryData<string, string[], string[]> Captures => new() {
            { "chrome", Array.Empty<string>(), new[] { "extension 51764 (trust_anchors) is sent with no trust anchor" } },
            { "curl-tls12-http11", Array.Empty<string>(), Array.Empty<string>() },
            { "java-jsse", Array.Empty<string>(), Array.Empty<string>() },
            { "node-tls", Array.Empty<string>(), Array.Empty<string>() },
            {
                "firefox",
                Array.Empty<string>(),
                new[] { "extension 27 (compress_certificate) is sent without algorithm 3" }
            },
            {
                "gnutls-cli",
                Array.Empty<string>(),
                new[] { "group 0x11EB is not offered", "group 0x11ED is not offered" }
            },
            {
                "curl-openssl",
                new[] { "extension 49 (post_handshake_auth)" },
                new[] { "group 0x11EB is not offered", "group 0x11ED is not offered" }
            },
            {
                "openssl-s-client",
                Array.Empty<string>(),
                new[] { "group 0x11EB is not offered", "group 0x11ED is not offered" }
            },
            {
                "python-ssl",
                Array.Empty<string>(),
                new[] { "group 0x11EB is not offered", "group 0x11ED is not offered" }
            }
        };

        [Theory]
        [MemberData(nameof(Captures))]
        public void BestEffort_On_A_Captured_Client(string name, string[] leftOut, string[] adjusted)
        {
            var fingerprint = ClientHelloCapturesTests.Fingerprint(ClientHelloCapturesTests.ReadCapture(name))!;
            var mirror = ClientHelloMirror.Create(fingerprint, BouncyCastleCapabilities.Instance, false);

            Assert.True(mirror.IsAvailable);
            Assert.Equal(leftOut, mirror.LeftOut);
            Assert.Equal(adjusted, mirror.Adjusted);
            Assert.Equal(leftOut.Length == 0, mirror.KeepsFingerprint);
            Assert.Empty(mirror.Unsupported);
            Assert.Equal(fingerprint.CipherSuites.ToArray(), mirror.CipherSuites);
            Assert.Equal(fingerprint.SignatureAlgorithms.ToArray(), mirror.SignatureAlgorithms);
        }

        [Theory]
        [MemberData(nameof(ClientHelloCapturesTests.AllCaptures), MemberType = typeof(ClientHelloCapturesTests))]
        public void Exact_On_A_Captured_Client_Offers_All_Of_It(string name)
        {
            var fingerprint = ClientHelloCapturesTests.Fingerprint(ClientHelloCapturesTests.ReadCapture(name))!;

            var bestEffort = ClientHelloMirror.Create(fingerprint, BouncyCastleCapabilities.Instance, false);
            var exact = ClientHelloMirror.Create(fingerprint, BouncyCastleCapabilities.Instance, true);

            Assert.True(exact.IsExact);
            Assert.Equal(fingerprint.CipherSuites.ToArray(), exact.CipherSuites);
            Assert.Equal(fingerprint.SupportedGroups.ToArray(), exact.SupportedGroups);
            Assert.Equal(fingerprint.SignatureAlgorithms.ToArray(), exact.SignatureAlgorithms);
            Assert.Equal(fingerprint.Extensions.ToArray(), ExtensionTypes(exact));

            // What best effort gives up is what exact takes a risk on.
            Assert.Equal(bestEffort.IsExact, exact.Unsupported.Count == 0);
        }

        [Fact]
        public void Every_Capture_Has_An_Expected_Outcome()
        {
            static string[] Names(System.Collections.Generic.IEnumerable<object[]> rows) =>
                rows.Select(r => (string) r[0]).OrderBy(n => n).ToArray();

            Assert.Equal(Names(ClientHelloCapturesTests.AllCaptures), Names(Captures));
        }
    }
}
