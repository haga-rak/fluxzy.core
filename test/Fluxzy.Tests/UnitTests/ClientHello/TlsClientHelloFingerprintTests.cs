// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Fluxzy.Core.ClientHello;
using Xunit;
using static Fluxzy.Tests.UnitTests.ClientHello.ClientHelloBytes;

namespace Fluxzy.Tests.UnitTests.ClientHello
{
    public class TlsClientHelloFingerprintTests
    {
        internal static TlsClientHelloFingerprint Create(byte[] handshake)
        {
            Assert.Equal(ClientHelloParseStatus.Success, ClientHelloParser.TryParse(handshake, out var view));

            return TlsClientHelloFingerprint.Create(view);
        }

        /// <summary>
        ///     The last two sections of JA4, written from the specification: twelve hexadecimal
        ///     characters of the SHA-256 of a comma separated list.
        /// </summary>
        private static string Ja4Hash(string list)
        {
            return Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(list))).ToLowerInvariant().Substring(0, 12);
        }

        [Fact]
        public void Lists_Are_Exposed_In_Wire_Order()
        {
            var fingerprint = Create(Handshake(Body(
                Concat(
                    ServerName("example.com"),
                    SupportedGroups(0x11EC, 0x001D, 0x0017),
                    EcPointFormats(0x00, 0x01),
                    SignatureAlgorithms(0x0804, 0x0403),
                    Alpn("h2", "http/1.1"),
                    SupportedVersions(0x0304, 0x0303),
                    KeyShare(0x11, (0x11EC, 1216), (0x001D, 32))),
                new ushort[] { 0x1302, 0x1301, 0xC02F },
                compressionMethods: new byte[] { 0x01, 0x00 })));

            Assert.Equal(0x0303, fingerprint.LegacyVersion);
            Assert.Equal(new ushort[] { 0x1302, 0x1301, 0xC02F }, fingerprint.CipherSuites.ToArray());
            Assert.Equal(new byte[] { 0x01, 0x00 }, fingerprint.CompressionMethods.ToArray());
            Assert.Equal(new ushort[] { 0, 10, 11, 13, 16, 43, 51 }, fingerprint.Extensions.ToArray());
            Assert.Equal(new ushort[] { 0x11EC, 0x001D, 0x0017 }, fingerprint.SupportedGroups.ToArray());
            Assert.Equal(new byte[] { 0x00, 0x01 }, fingerprint.EcPointFormats.ToArray());
            Assert.Equal(new ushort[] { 0x0804, 0x0403 }, fingerprint.SignatureAlgorithms.ToArray());
            Assert.Equal(new ushort[] { 0x0304, 0x0303 }, fingerprint.SupportedVersions.ToArray());
            Assert.Equal(new ushort[] { 0x11EC, 0x001D }, fingerprint.KeyShareGroups.ToArray());
            Assert.Equal(new[] { "h2", "http/1.1" }, fingerprint.AlpnProtocols);
            Assert.False(fingerprint.ExtensionOrderVaries);
        }

        [Fact]
        public void Hello_Without_Extensions_Has_Empty_Lists()
        {
            var fingerprint = Create(Handshake(Body(null, legacyVersion: 0x0301)));

            Assert.Equal(0x0301, fingerprint.LegacyVersion);
            Assert.True(fingerprint.Extensions.IsEmpty);
            Assert.True(fingerprint.SupportedGroups.IsEmpty);
            Assert.True(fingerprint.KeyShareGroups.IsEmpty);
            Assert.Empty(fingerprint.AlpnProtocols);
            Assert.False(fingerprint.HasExtension(TlsExtensionTypes.ServerName));
        }

        [Fact]
        public void Grease_Is_Normalized_In_Every_List()
        {
            var fingerprint = Create(Handshake(Body(
                Concat(
                    Extension(0x3A3A),
                    SupportedGroups(0x4A4A, 0x001D),
                    SignatureAlgorithms(0x5A5A, 0x0403),
                    SupportedVersions(0x6A6A, 0x0304),
                    KeyShare(0x11, (0x7A7A, 1), (0x001D, 32)),
                    Extension(0x8A8A, 0x00)),
                new ushort[] { 0x2A2A, 0x1301 })));

            const ushort grease = TlsExtensionTypes.NormalizedGrease;

            Assert.Equal(new ushort[] { grease, 0x1301 }, fingerprint.CipherSuites.ToArray());
            Assert.Equal(new ushort[] { grease, 10, 13, 43, 51, grease }, fingerprint.Extensions.ToArray());
            Assert.Equal(new ushort[] { grease, 0x001D }, fingerprint.SupportedGroups.ToArray());
            Assert.Equal(new ushort[] { grease, 0x0403 }, fingerprint.SignatureAlgorithms.ToArray());
            Assert.Equal(new ushort[] { grease, 0x0304 }, fingerprint.SupportedVersions.ToArray());
            Assert.Equal(new ushort[] { grease, 0x001D }, fingerprint.KeyShareGroups.ToArray());
        }

        [Fact]
        public void Opaque_Extension_Payload_Is_Kept()
        {
            var fingerprint = Create(Hello(Extension(27, 0x02, 0x00, 0x02), Extension(45, 0x01, 0x01)));

            Assert.True(fingerprint.TryGetOpaqueExtension(27, out var compressCertificate));
            Assert.True(fingerprint.TryGetOpaqueExtension(45, out var pskModes));
            Assert.Equal(new byte[] { 0x02, 0x00, 0x02 }, compressCertificate.ToArray());
            Assert.Equal(new byte[] { 0x01, 0x01 }, pskModes.ToArray());
        }

        [Fact]
        public void Empty_Opaque_Extension_Is_Kept_As_Empty()
        {
            var fingerprint = Create(Hello(Extension(23)));

            Assert.True(fingerprint.TryGetOpaqueExtension(23, out var payload));
            Assert.True(payload.IsEmpty);
        }

        [Theory]
        [InlineData(TlsExtensionTypes.ServerName)]
        [InlineData(TlsExtensionTypes.Padding)]
        [InlineData(TlsExtensionTypes.SessionTicket)]
        [InlineData(TlsExtensionTypes.PreSharedKey)]
        [InlineData(TlsExtensionTypes.Cookie)]
        [InlineData(TlsExtensionTypes.EncryptedClientHello)]
        [InlineData((ushort) 0x9A9A)]
        public void Volatile_Extension_Is_Listed_But_Its_Payload_Is_Not_Kept(ushort type)
        {
            // A payload that is valid for server_name and harmless for the others.
            var payload = Vector16(HostNameEntry("example.com"));
            var fingerprint = Create(Hello(Extension(type, payload)));

            Assert.True(fingerprint.HasExtension(TlsExtensionTypes.NormalizeGrease(type)));
            Assert.False(fingerprint.TryGetOpaqueExtension(type, out _));
        }

        [Fact]
        public void Typed_Extension_Has_No_Opaque_Payload()
        {
            var fingerprint = Create(Hello(SupportedGroups(0x001D)));

            Assert.False(fingerprint.TryGetOpaqueExtension(TlsExtensionTypes.SupportedGroups, out _));
        }

        [Fact]
        public void Opaque_Payload_At_Limit_Is_Kept_And_Above_Is_Dropped()
        {
            var atLimit = Create(Hello(Extension(0x7777, new byte[TlsExtensionTypes.MaxOpaquePayloadLength])));
            var above = Create(Hello(Extension(0x7777, new byte[TlsExtensionTypes.MaxOpaquePayloadLength + 1])));

            Assert.True(atLimit.TryGetOpaqueExtension(0x7777, out var payload));
            Assert.Equal(TlsExtensionTypes.MaxOpaquePayloadLength, payload.Length);
            Assert.True(above.HasExtension(0x7777));
            Assert.False(above.TryGetOpaqueExtension(0x7777, out _));
        }

        [Fact]
        public void Absent_Extension_Has_No_Opaque_Payload()
        {
            Assert.False(Create(Hello(Extension(23))).TryGetOpaqueExtension(24, out _));
        }

        [Fact]
        public void Alpn_Name_Keeps_Every_Byte()
        {
            var name = new byte[] { 0x68, 0xE9, 0x00, 0xFF };
            var fingerprint = Create(Hello(Alpn(name)));

            Assert.Equal(name, fingerprint.AlpnProtocols[0].Select(c => (byte) c).ToArray());
        }

        // ----- JA3 -----

        [Fact]
        public void Ja3_Leaves_Grease_Out_And_Keeps_The_Order()
        {
            var fingerprint = Create(Handshake(Body(
                Concat(
                    Extension(0x3A3A),
                    Extension(23),
                    ServerName("example.com"),
                    SupportedGroups(0x4A4A, 0x001D, 0x0017),
                    EcPointFormats(0x00, 0x01),
                    Extension(0x8A8A, 0x00)),
                new ushort[] { 0x2A2A, 0xC02F, 0x1301 })));

            Assert.Equal("771,49199-4865,23-0-10-11,29-23,0-1", fingerprint.Ja3);
            Assert.Equal(
                Convert.ToHexString(MD5.HashData(Encoding.ASCII.GetBytes(fingerprint.Ja3))).ToLowerInvariant(),
                fingerprint.Ja3Hash);
        }

        [Fact]
        public void Ja3_Of_A_Hello_Without_Extensions_Has_Empty_Sections()
        {
            var fingerprint = Create(Handshake(Body(null, new ushort[] { 0x002F, 0x0035 }, 0x0301)));

            Assert.Equal("769,47-53,,,", fingerprint.Ja3);
        }

        // ----- JA4 -----

        [Fact]
        public void Ja4_Sorts_Ciphers_And_Extensions_But_Not_Signature_Algorithms()
        {
            var fingerprint = Create(Handshake(Body(
                Concat(
                    Extension(0x3A3A),
                    SupportedVersions(0x6A6A, 0x0304, 0x0303),
                    Extension(23),
                    ServerName("example.com"),
                    Alpn("h2", "http/1.1"),
                    SignatureAlgorithms(0x0804, 0x5A5A, 0x0403),
                    SupportedGroups(0x001D)),
                new ushort[] { 0x2A2A, 0xC02F, 0x1301 })));

            // 2 ciphers and 6 extensions without GREASE. SNI (0000) and ALPN (0010) are counted
            // but not hashed.
            var expected = "t13d0206h2"
                           + "_" + Ja4Hash("1301,c02f")
                           + "_" + Ja4Hash("000a,000d,0017,002b_0804,0403");

            Assert.Equal(expected, fingerprint.Ja4);
        }

        [Fact]
        public void Ja4_Without_Signature_Algorithms_Hashes_The_Extensions_Alone()
        {
            var fingerprint = Create(Hello(Extension(23), SupportedGroups(0x001D)));

            Assert.Equal("t12i030200_" + Ja4Hash("1301,1302,c02f") + "_" + Ja4Hash("000a,0017"), fingerprint.Ja4);
        }

        [Fact]
        public void Ja4_Without_Extensions_Uses_Zeros()
        {
            var fingerprint = Create(Handshake(Body(null, new ushort[] { 0x002F }, 0x0301)));

            Assert.Equal("t10i010000_" + Ja4Hash("002f") + "_000000000000", fingerprint.Ja4);
        }

        [Fact]
        public void Ja4_With_Only_Sni_And_Alpn_Uses_Zeros_For_The_Extension_Hash()
        {
            var fingerprint = Create(Hello(ServerName("example.com"), Alpn("h2")));

            Assert.Equal("t12d0302h2_" + Ja4Hash("1301,1302,c02f") + "_000000000000", fingerprint.Ja4);
        }

        [Fact]
        public void Ja4_Without_Ciphers_Uses_Zeros()
        {
            var fingerprint = Create(Handshake(Body(Extension(23), Array.Empty<ushort>())));

            Assert.Equal("t12i000100_000000000000_" + Ja4Hash("0017"), fingerprint.Ja4);
        }

        [Theory]
        [InlineData(0x0304, "13")]
        [InlineData(0x0303, "12")]
        [InlineData(0x0302, "11")]
        [InlineData(0x0301, "10")]
        [InlineData(0x0300, "s3")]
        [InlineData(0x0002, "s2")]
        [InlineData(0x0305, "00")]
        public void Ja4_Version_Comes_From_The_Legacy_Version_When_No_Supported_Versions(int version, string expected)
        {
            var fingerprint = Create(Handshake(Body(null, legacyVersion: (ushort) version)));

            Assert.Equal(expected, fingerprint.Ja4.Substring(1, 2));
        }

        [Fact]
        public void Ja4_Version_Is_The_Highest_Supported_Version_Whatever_The_Order()
        {
            var fingerprint = Create(Hello(SupportedVersions(0x0302, 0xFAFA, 0x0304, 0x0303)));

            Assert.Equal("13", fingerprint.Ja4.Substring(1, 2));
        }

        [Fact]
        public void Ja4_Version_Ignores_A_Supported_Versions_List_Holding_Only_Grease()
        {
            var fingerprint = Create(Hello(SupportedVersions(0xFAFA)));

            Assert.Equal("12", fingerprint.Ja4.Substring(1, 2));
        }

        [Theory]
        [InlineData("h2", "h2")]
        [InlineData("http/1.1", "h1")]
        [InlineData("a", "aa")]
        [InlineData("Z9", "Z9")]
        public void Ja4_Alpn_Is_The_First_And_Last_Character_Of_The_First_Protocol(string protocol, string expected)
        {
            var fingerprint = Create(Hello(Alpn(protocol, "other")));

            Assert.Equal(expected, fingerprint.Ja4.Substring(8, 2));
        }

        [Theory]
        [InlineData(new byte[] { 0xAB }, "ab")]
        [InlineData(new byte[] { 0xAB, 0xCD }, "ad")]
        [InlineData(new byte[] { 0x68, 0x2F }, "6f")]       // "h/": last one is not alphanumeric
        [InlineData(new byte[] { 0x2F, 0x68 }, "28")]       // "/h": first one is not alphanumeric
        [InlineData(new byte[] { 0x30, 0xAB, 0xCD, 0x31 }, "01")]
        public void Ja4_Alpn_Falls_Back_To_Hexadecimal_For_Other_Characters(byte[] protocol, string expected)
        {
            var fingerprint = Create(Hello(Alpn(protocol)));

            Assert.Equal(expected, fingerprint.Ja4.Substring(8, 2));
        }

        [Fact]
        public void Ja4_Alpn_Is_Zeros_When_The_List_Is_Empty()
        {
            var fingerprint = Create(Hello(Extension(TlsExtensionTypes.ApplicationLayerProtocolNegotiation, 0x00, 0x00)));

            Assert.Equal("00", fingerprint.Ja4.Substring(8, 2));
        }

        [Fact]
        public void Ja4_Counts_Are_Capped_At_99()
        {
            var ciphers = Enumerable.Range(0, 120).Select(i => (ushort) (0x0100 + i)).ToArray();
            var fingerprint = Create(Handshake(Body(Extension(23), ciphers)));

            Assert.Equal("9901", fingerprint.Ja4.Substring(4, 4));
        }

        [Fact]
        public void Ja4_Does_Not_Depend_On_The_Order_Of_Ciphers_And_Extensions()
        {
            var first = Create(Handshake(Body(
                Concat(Extension(23), SupportedGroups(0x001D), SignatureAlgorithms(0x0403)),
                new ushort[] { 0x1301, 0xC02F })));

            var second = Create(Handshake(Body(
                Concat(SignatureAlgorithms(0x0403), SupportedGroups(0x001D), Extension(23)),
                new ushort[] { 0xC02F, 0x1301 })));

            Assert.Equal(first.Ja4, second.Ja4);
            Assert.NotEqual(first.Ja3, second.Ja3);
        }
    }
}
