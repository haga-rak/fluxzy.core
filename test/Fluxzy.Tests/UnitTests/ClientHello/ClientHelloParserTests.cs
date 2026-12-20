// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Linq;
using Fluxzy.Core.ClientHello;
using Xunit;
using static Fluxzy.Tests.UnitTests.ClientHello.ClientHelloBytes;

namespace Fluxzy.Tests.UnitTests.ClientHello
{
    public class ClientHelloParserTests
    {
        // ----- Handshake header -----

        [Fact]
        public void Empty_Input_Is_Incomplete()
        {
            Assert.Equal(ClientHelloParseStatus.Incomplete, ParsedClientHello.Parse(Array.Empty<byte>()).Status);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void Partial_Header_Is_Incomplete(int length)
        {
            var hello = Hello();

            Assert.Equal(ClientHelloParseStatus.Incomplete,
                ParsedClientHello.Parse(hello.AsSpan(0, length).ToArray()).Status);
        }

        [Theory]
        [InlineData(0x00)] // hello_request
        [InlineData(0x02)] // server_hello
        [InlineData(0x0B)] // certificate
        [InlineData(0xFF)]
        public void Other_Handshake_Type_Is_Not_A_ClientHello(byte handshakeType)
        {
            Assert.Equal(ClientHelloParseStatus.NotClientHello,
                ParsedClientHello.Parse(Handshake(Body(null), handshakeType)).Status);

            // Known from the first byte alone.
            Assert.Equal(ClientHelloParseStatus.NotClientHello,
                ParsedClientHello.Parse(new[] { handshakeType }).Status);
        }

        [Fact]
        public void Body_Larger_Than_Limit_Is_Too_Large()
        {
            var header = Concat(new byte[] { 0x01 }, UInt24(ClientHelloParser.MaxBodyLength + 1));

            Assert.Equal(ClientHelloParseStatus.TooLarge, ParsedClientHello.Parse(header).Status);
        }

        [Fact]
        public void Body_At_Limit_Is_Accepted()
        {
            // An unknown extension pads the body up to the limit exactly.
            var baseLength = Body(Extension(0xAAAA)).Length;
            var body = Body(Extension(0xAAAA, new byte[ClientHelloParser.MaxBodyLength - baseLength]));

            Assert.Equal(ClientHelloParser.MaxBodyLength, body.Length);
            Assert.Equal(ClientHelloParseStatus.Success, ParsedClientHello.Parse(Handshake(body)).Status);
        }

        [Fact]
        public void Body_Shorter_Than_Declared_Is_Incomplete()
        {
            var hello = Hello(ServerName("example.com"));

            Assert.Equal(ClientHelloParseStatus.Incomplete,
                ParsedClientHello.Parse(hello.AsSpan(0, hello.Length - 1).ToArray()).Status);
        }

        [Fact]
        public void Bytes_After_The_Message_Are_Ignored()
        {
            var hello = Hello(ServerName("example.com"));
            var parsed = ParsedClientHello.Parse(Concat(hello, new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }));

            Assert.Equal(ClientHelloParseStatus.Success, parsed.Status);
            Assert.Equal(hello.Length, parsed.MessageLength);
            Assert.Equal("example.com", parsed.ServerName);
        }

        // ----- Fixed part -----

        [Fact]
        public void Hello_Without_Extension_Block_Is_Parsed()
        {
            var parsed = ParsedClientHello.Parse(Handshake(Body(null, legacyVersion: 0x0301)));

            Assert.Equal(ClientHelloParseStatus.Success, parsed.Status);
            Assert.Equal(0x0301, parsed.LegacyVersion);
            Assert.Equal(UInt16List(DefaultCipherSuites), parsed.CipherSuites);
            Assert.Equal(new byte[] { 0x00 }, parsed.CompressionMethods);
            Assert.Equal(0, parsed.ExtensionCount);
            Assert.False(parsed.HasServerNameExtension);
            Assert.Equal(string.Empty, parsed.ServerName);
        }

        [Fact]
        public void Hello_With_Empty_Extension_Block_Is_Parsed()
        {
            var parsed = ParsedClientHello.Parse(Handshake(Body(Array.Empty<byte>())));

            Assert.Equal(ClientHelloParseStatus.Success, parsed.Status);
            Assert.Equal(0, parsed.ExtensionCount);
        }

        [Fact]
        public void Session_Id_Is_Skipped()
        {
            var body = Body(ServerName("example.com"), sessionId: Enumerable.Repeat((byte) 0xAB, 32).ToArray());
            var parsed = ParsedClientHello.Parse(Handshake(body));

            Assert.Equal(ClientHelloParseStatus.Success, parsed.Status);
            Assert.Equal("example.com", parsed.ServerName);
        }

        [Fact]
        public void Empty_Cipher_List_Is_Reported_As_It_Is()
        {
            var parsed = ParsedClientHello.Parse(Handshake(Body(null, Array.Empty<ushort>())));

            Assert.Equal(ClientHelloParseStatus.Success, parsed.Status);
            Assert.Empty(parsed.CipherSuites);
        }

        [Fact]
        public void Odd_Cipher_List_Length_Is_Malformed()
        {
            var body = Concat(
                UInt16(0x0303), new byte[32], Vector8(Array.Empty<byte>()),
                Vector16(new byte[] { 0x13, 0x01, 0x13 }),
                Vector8(new byte[] { 0x00 }));

            Assert.Equal(ClientHelloParseStatus.Malformed, ParsedClientHello.Parse(Handshake(body)).Status);
        }

        [Theory]
        [InlineData(1)]   // inside legacy_version
        [InlineData(20)]  // inside random
        [InlineData(34)]  // session id length missing
        [InlineData(35)]  // cipher suites length missing
        [InlineData(37)]  // inside cipher suites
        [InlineData(43)]  // compression methods length missing
        [InlineData(44)]  // inside compression methods
        public void Body_Ending_Inside_The_Fixed_Part_Is_Malformed(int bodyLength)
        {
            var body = Body(null).AsSpan(0, bodyLength).ToArray();

            Assert.Equal(ClientHelloParseStatus.Malformed, ParsedClientHello.Parse(Handshake(body)).Status);
        }

        [Fact]
        public void Session_Id_Overrunning_The_Body_Is_Malformed()
        {
            var body = Concat(UInt16(0x0303), new byte[32], new byte[] { 0xFF, 0x01, 0x02 });

            Assert.Equal(ClientHelloParseStatus.Malformed, ParsedClientHello.Parse(Handshake(body)).Status);
        }

        // ----- Extension block framing -----

        [Fact]
        public void Extension_Block_Overrunning_The_Body_Is_Malformed()
        {
            var body = Concat(Body(null), UInt16(10), new byte[4]);

            Assert.Equal(ClientHelloParseStatus.Malformed, ParsedClientHello.Parse(Handshake(body)).Status);
        }

        [Fact]
        public void Single_Byte_After_Compression_Methods_Is_Malformed()
        {
            var body = Concat(Body(null), new byte[] { 0x00 });

            Assert.Equal(ClientHelloParseStatus.Malformed, ParsedClientHello.Parse(Handshake(body)).Status);
        }

        [Fact]
        public void Bytes_After_The_Extension_Block_Are_Malformed()
        {
            var body = Concat(Body(ServerName("example.com")), new byte[] { 0x00 });

            Assert.Equal(ClientHelloParseStatus.Malformed, ParsedClientHello.Parse(Handshake(body)).Status);
        }

        [Fact]
        public void Extension_Overrunning_The_Block_Is_Malformed()
        {
            var extensions = Concat(UInt16(0xAAAA), UInt16(8), new byte[4]);

            Assert.Equal(ClientHelloParseStatus.Malformed,
                ParsedClientHello.Parse(Handshake(Body(extensions))).Status);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void Truncated_Extension_Header_Is_Malformed(int headerLength)
        {
            var extensions = Concat(ServerName("example.com"), new byte[headerLength]);

            Assert.Equal(ClientHelloParseStatus.Malformed,
                ParsedClientHello.Parse(Handshake(Body(extensions))).Status);
        }

        [Fact]
        public void Duplicate_Extension_Is_Malformed()
        {
            Assert.Equal(ClientHelloParseStatus.Malformed,
                ParsedClientHello.Parse(Hello(Extension(0xAAAA), ServerName("example.com"), Extension(0xAAAA))).Status);
        }

        [Fact]
        public void Two_Different_Grease_Extensions_Are_Accepted()
        {
            var parsed = ParsedClientHello.Parse(Hello(Extension(0x2A2A), ServerName("example.com"), Extension(0x8A8A, 0x00)));

            Assert.Equal(ClientHelloParseStatus.Success, parsed.Status);
            Assert.Equal(new ushort[] { 0x2A2A, 0x0000, 0x8A8A }, parsed.ExtensionTypes);
        }

        [Fact]
        public void Extension_Count_At_Limit_Is_Accepted_And_Above_Is_Too_Large()
        {
            byte[][] Extensions(int count) =>
                Enumerable.Range(0, count).Select(i => Extension((ushort) (0x4000 + i))).ToArray();

            var atLimit = ParsedClientHello.Parse(Hello(Extensions(ClientHelloParser.MaxExtensionCount)));
            var above = ParsedClientHello.Parse(Hello(Extensions(ClientHelloParser.MaxExtensionCount + 1)));

            Assert.Equal(ClientHelloParseStatus.Success, atLimit.Status);
            Assert.Equal(ClientHelloParser.MaxExtensionCount, atLimit.ExtensionCount);
            Assert.Equal(ClientHelloParseStatus.TooLarge, above.Status);
        }

        [Fact]
        public void Unknown_Extension_With_Any_Payload_Is_Accepted()
        {
            var parsed = ParsedClientHello.Parse(Hello(Extension(0x7777, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF)));

            Assert.Equal(ClientHelloParseStatus.Success, parsed.Status);
            Assert.Equal(new ushort[] { 0x7777 }, parsed.ExtensionTypes);
        }

        // ----- Known extensions -----

        [Fact]
        public void All_Known_Extensions_Are_Exposed()
        {
            var parsed = ParsedClientHello.Parse(Hello(
                ServerName("example.com"),
                SupportedGroups(0x11EC, 0x001D, 0x0017),
                EcPointFormats(0x00, 0x01),
                SignatureAlgorithms(0x0403, 0x0804),
                Alpn("h2", "http/1.1"),
                SupportedVersions(0x0304, 0x0303),
                KeyShare(0x11, (0x11EC, 1216), (0x001D, 32))));

            Assert.Equal(ClientHelloParseStatus.Success, parsed.Status);
            Assert.Equal(7, parsed.ExtensionCount);
            Assert.Equal(new ushort[] { 0, 10, 11, 13, 16, 43, 51 }, parsed.ExtensionTypes);
            Assert.True(parsed.HasServerNameExtension);
            Assert.Equal("example.com", parsed.ServerName);
            Assert.Equal(UInt16List(0x11EC, 0x001D, 0x0017), parsed.SupportedGroups);
            Assert.Equal(new byte[] { 0x00, 0x01 }, parsed.EcPointFormats);
            Assert.Equal(UInt16List(0x0403, 0x0804), parsed.SignatureAlgorithms);
            Assert.Equal(Concat(Vector8("h2"u8.ToArray()), Vector8("http/1.1"u8.ToArray())), parsed.AlpnProtocols);
            Assert.Equal(UInt16List(0x0304, 0x0303), parsed.SupportedVersions);
            Assert.Equal(4 + 1216 + 4 + 32, parsed.KeyShares.Length);
        }

        [Fact]
        public void Server_Name_Takes_The_First_Host_Name_Entry()
        {
            var list = Concat(NameEntry(0x01, "ignored"), HostNameEntry("first.example.com"), HostNameEntry("second.example.com"));
            var parsed = ParsedClientHello.Parse(Hello(Extension(TlsExtensionTypes.ServerName, Vector16(list))));

            Assert.Equal(ClientHelloParseStatus.Success, parsed.Status);
            Assert.Equal("first.example.com", parsed.ServerName);
        }

        [Fact]
        public void Server_Name_Without_Host_Name_Entry_Is_Present_But_Empty()
        {
            var parsed = ParsedClientHello.Parse(
                Hello(Extension(TlsExtensionTypes.ServerName, Vector16(NameEntry(0x01, "other")))));

            Assert.Equal(ClientHelloParseStatus.Success, parsed.Status);
            Assert.True(parsed.HasServerNameExtension);
            Assert.Equal(string.Empty, parsed.ServerName);
        }

        [Fact]
        public void Server_Name_With_Empty_Host_Name_Is_Present_But_Empty()
        {
            var parsed = ParsedClientHello.Parse(Hello(ServerName(string.Empty)));

            Assert.Equal(ClientHelloParseStatus.Success, parsed.Status);
            Assert.True(parsed.HasServerNameExtension);
            Assert.Equal(string.Empty, parsed.ServerName);
        }

        public static TheoryData<string, byte[]> MalformedExtensions => new() {
            { "server_name: no list", Extension(TlsExtensionTypes.ServerName) },
            { "server_name: list longer than extension", Extension(TlsExtensionTypes.ServerName, 0x00, 0x09, 0x00, 0x00, 0x01, 0x61) },
            { "server_name: list shorter than extension", Extension(TlsExtensionTypes.ServerName, Concat(Vector16(HostNameEntry("a")), new byte[] { 0x00 })) },
            { "server_name: name longer than list", Extension(TlsExtensionTypes.ServerName, Vector16(new byte[] { 0x00, 0x00, 0x09, 0x61 })) },
            { "server_name: truncated entry header", Extension(TlsExtensionTypes.ServerName, Vector16(Concat(HostNameEntry("a"), new byte[] { 0x00, 0x00 }))) },
            { "supported_groups: no list", Extension(TlsExtensionTypes.SupportedGroups) },
            { "supported_groups: odd length", Extension(TlsExtensionTypes.SupportedGroups, Vector16(new byte[] { 0x00, 0x1D, 0x00 })) },
            { "supported_groups: list longer than extension", Extension(TlsExtensionTypes.SupportedGroups, 0x00, 0x04, 0x00, 0x1D) },
            { "supported_groups: list shorter than extension", Extension(TlsExtensionTypes.SupportedGroups, 0x00, 0x02, 0x00, 0x1D, 0x00, 0x17) },
            { "ec_point_formats: no list", Extension(TlsExtensionTypes.EcPointFormats) },
            { "ec_point_formats: list longer than extension", Extension(TlsExtensionTypes.EcPointFormats, 0x02, 0x00) },
            { "ec_point_formats: list shorter than extension", Extension(TlsExtensionTypes.EcPointFormats, 0x01, 0x00, 0x01) },
            { "signature_algorithms: odd length", Extension(TlsExtensionTypes.SignatureAlgorithms, Vector16(new byte[] { 0x04, 0x03, 0x08 })) },
            { "signature_algorithms: list longer than extension", Extension(TlsExtensionTypes.SignatureAlgorithms, 0x00, 0x04, 0x04, 0x03) },
            { "alpn: no list", Extension(TlsExtensionTypes.ApplicationLayerProtocolNegotiation) },
            { "alpn: name longer than list", Extension(TlsExtensionTypes.ApplicationLayerProtocolNegotiation, Vector16(new byte[] { 0x05, 0x68, 0x32 })) },
            { "alpn: list longer than extension", Extension(TlsExtensionTypes.ApplicationLayerProtocolNegotiation, 0x00, 0x09, 0x02, 0x68, 0x32) },
            { "supported_versions: no list", Extension(TlsExtensionTypes.SupportedVersions) },
            { "supported_versions: odd length", Extension(TlsExtensionTypes.SupportedVersions, Vector8(new byte[] { 0x03, 0x04, 0x03 })) },
            { "supported_versions: list longer than extension", Extension(TlsExtensionTypes.SupportedVersions, 0x04, 0x03, 0x04) },
            { "key_share: no list", Extension(TlsExtensionTypes.KeyShare) },
            { "key_share: key longer than list", Extension(TlsExtensionTypes.KeyShare, Vector16(new byte[] { 0x00, 0x1D, 0x00, 0x20, 0x01 })) },
            { "key_share: truncated entry header", Extension(TlsExtensionTypes.KeyShare, Vector16(new byte[] { 0x00, 0x1D, 0x00 })) },
            { "key_share: list longer than extension", Extension(TlsExtensionTypes.KeyShare, 0x00, 0x09, 0x00, 0x1D, 0x00, 0x00) }
        };

        [Theory]
        [MemberData(nameof(MalformedExtensions))]
        public void Known_Extension_With_Inconsistent_Length_Is_Malformed(string description, byte[] extension)
        {
            Assert.NotNull(description);

            // Surrounded by valid extensions, so that only the tested one can be at fault.
            var parsed = ParsedClientHello.Parse(Hello(Extension(0x5555), extension, Extension(0x6666)));

            Assert.Equal(ClientHelloParseStatus.Malformed, parsed.Status);
            Assert.Equal(0, parsed.ExtensionCount);
        }

        [Fact]
        public void Empty_Lists_Are_Reported_As_They_Are()
        {
            var parsed = ParsedClientHello.Parse(Hello(
                Extension(TlsExtensionTypes.SupportedGroups, 0x00, 0x00),
                Extension(TlsExtensionTypes.EcPointFormats, 0x00),
                Extension(TlsExtensionTypes.SignatureAlgorithms, 0x00, 0x00),
                Extension(TlsExtensionTypes.ApplicationLayerProtocolNegotiation, 0x00, 0x00),
                Extension(TlsExtensionTypes.SupportedVersions, 0x00),
                Extension(TlsExtensionTypes.KeyShare, 0x00, 0x00)));

            Assert.Equal(ClientHelloParseStatus.Success, parsed.Status);
            Assert.Equal(6, parsed.ExtensionCount);
            Assert.Empty(parsed.SupportedGroups);
            Assert.Empty(parsed.KeyShares);
        }

        [Fact]
        public void Failed_Parse_Leaves_No_Partial_View()
        {
            // The SNI is read before the extension that breaks the message.
            var parsed = ParsedClientHello.Parse(
                Hello(ServerName("example.com"), Extension(TlsExtensionTypes.SupportedGroups)));

            Assert.Equal(ClientHelloParseStatus.Malformed, parsed.Status);
            Assert.Equal(string.Empty, parsed.ServerName);
            Assert.False(parsed.HasServerNameExtension);
            Assert.Empty(parsed.CipherSuites);
        }

        // ----- GREASE -----

        [Fact]
        public void Grease_Values_Are_Exactly_The_Sixteen_Reserved_Ones()
        {
            var grease = Enumerable.Range(0, 65536).Where(v => TlsExtensionTypes.IsGrease((ushort) v)).ToArray();

            Assert.Equal(new[] {
                0x0A0A, 0x1A1A, 0x2A2A, 0x3A3A, 0x4A4A, 0x5A5A, 0x6A6A, 0x7A7A,
                0x8A8A, 0x9A9A, 0xAAAA, 0xBABA, 0xCACA, 0xDADA, 0xEAEA, 0xFAFA
            }, grease);
        }
    }
}
