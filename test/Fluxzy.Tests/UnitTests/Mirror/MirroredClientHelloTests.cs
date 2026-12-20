// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Net.Security;
using System.Security.Authentication;
using System.Threading.Tasks;
using Fluxzy.Clients.Ssl;
using Fluxzy.Clients.Ssl.BouncyCastle;
using Fluxzy.Clients.Ssl.Mirror;
using Fluxzy.Core.ClientHello;
using Fluxzy.Tests._Fixtures;
using Fluxzy.Tests.UnitTests.ClientHello;
using Xunit;
using static Fluxzy.Tests.UnitTests.ClientHello.ClientHelloBytes;

#pragma warning disable SYSLIB0039

namespace Fluxzy.Tests.UnitTests.Mirror
{
    /// <summary>
    ///     The ClientHello the engine of fluxzy puts on the wire for a mirror, read back with
    ///     the parser of the downstream side.
    /// </summary>
    public class MirroredClientHelloTests
    {
        private const string Host = "mirror.fluxzy.test";

        private static TlsClientHelloFingerprint Capture(string name)
        {
            return ClientHelloCapturesTests.Fingerprint(ClientHelloCapturesTests.ReadCapture(name))!;
        }

        private static ClientHelloMirror Mirror(TlsClientHelloFingerprint fingerprint, bool exact)
        {
            return ClientHelloMirror.Create(fingerprint, BouncyCastleCapabilities.Instance, exact);
        }

        private static async Task<ParsedClientHello> Send(
            ClientHelloMirror mirror, string targetHost = Host,
            List<SslApplicationProtocol>? applicationProtocols = null,
            SslProtocols enabledSslProtocols = SslProtocols.None)
        {
            var records = await UpstreamHelloRecorder.Record(
                new AdvancedTlsSettings { ClientHelloMirror = mirror }, targetHost, applicationProtocols,
                enabledSslProtocols);

            return ParsedClientHello.Parse(UpstreamHelloRecorder.Handshake(records));
        }

        private static ushort[] UInt16s(byte[] list)
        {
            var result = new ushort[list.Length / 2];

            for (var i = 0; i < result.Length; i++) {
                result[i] = BinaryPrimitives.ReadUInt16BigEndian(list.AsSpan(i * 2));
            }

            return result;
        }

        [Theory]
        [MemberData(nameof(ClientHelloCapturesTests.AllCaptures), MemberType = typeof(ClientHelloCapturesTests))]
        public async Task An_Exact_Mirror_Has_The_Ja3_And_The_Ja4_Of_The_Client(string name)
        {
            var client = Capture(name);
            var sent = UpstreamHelloRecorder.Fingerprint(await UpstreamHelloRecorder.Record(Mirror(client, true)));

            Assert.Equal(client.Ja4, sent.Ja4);
            Assert.Equal(client.Ja3, sent.Ja3);
            Assert.Equal(client.Ja3Hash, sent.Ja3Hash);
        }

        [Theory]
        [MemberData(nameof(ClientHelloCapturesTests.AllCaptures), MemberType = typeof(ClientHelloCapturesTests))]
        public async Task A_BestEffort_Mirror_Has_The_Ja4_Of_The_Client_When_Nothing_Is_Left_Out(string name)
        {
            var client = Capture(name);
            var mirror = Mirror(client, false);
            var sent = UpstreamHelloRecorder.Fingerprint(await UpstreamHelloRecorder.Record(mirror));

            Assert.Equal(mirror.KeepsFingerprint, client.Ja4 == sent.Ja4);

            // Cipher suites and extensions that are sent are in the order of the client.
            Assert.Equal(mirror.CipherSuites, sent.CipherSuites.ToArray());

            Assert.Equal(
                client.Extensions.ToArray().Where(sent.HasExtension),
                sent.Extensions.ToArray());

            if (mirror.IsExact)
                Assert.Equal(client.Ja3, sent.Ja3);
        }

        [Fact]
        public async Task Chrome_Keeps_Its_Ja3_And_Ja4_In_BestEffort()
        {
            var client = Capture("chrome");
            var sent = UpstreamHelloRecorder.Fingerprint(await UpstreamHelloRecorder.Record(Mirror(client, false)));

            Assert.Equal(client.Ja4, sent.Ja4);
            Assert.Equal(client.Ja3, sent.Ja3);
        }

        [Theory]
        [InlineData(false, new byte[] { 0x00, 0x00 })]
        [InlineData(true, null)]
        public async Task The_Trust_Anchors_Of_Chrome_Are_Only_Sent_By_An_Exact_Mirror(bool exact, byte[]? expected)
        {
            var client = Capture("chrome");

            Assert.True(client.TryGetOpaqueExtension(TlsExtensionTypes.TrustAnchors, out var anchors));

            var sent = UpstreamHelloRecorder.Fingerprint(await UpstreamHelloRecorder.Record(Mirror(client, exact)));

            Assert.True(sent.TryGetOpaqueExtension(TlsExtensionTypes.TrustAnchors, out var sentAnchors));
            Assert.Equal(expected ?? anchors.ToArray(), sentAnchors.ToArray());
        }

        [Fact]
        public async Task What_Belongs_To_A_Connection_Is_Made_Again()
        {
            var client = Capture("chrome");
            var mirror = Mirror(client, true);

            var first = await Send(mirror);
            var second = await Send(mirror);

            Assert.Equal(Host, first.ServerName);
            Assert.NotEqual(first.KeyShares, second.KeyShares);

            // One GREASE value in the cipher suites, where the client has it.
            var ciphers = UInt16s(first.CipherSuites);

            Assert.True(TlsExtensionTypes.IsGrease(ciphers[0]));
            Assert.Equal(1, ciphers.Count(TlsExtensionTypes.IsGrease));

            // The GREASE group has a key share, as in the ClientHello of the client.
            var groups = UInt16s(first.SupportedGroups);

            Assert.True(TlsExtensionTypes.IsGrease(groups[0]));
            Assert.Equal(groups[0], BinaryPrimitives.ReadUInt16BigEndian(first.KeyShares));

            // Two GREASE extensions with different types, at both ends.
            Assert.True(TlsExtensionTypes.IsGrease(first.ExtensionTypes[0]));
            Assert.True(TlsExtensionTypes.IsGrease(first.ExtensionTypes[^1]));
            Assert.NotEqual(first.ExtensionTypes[0], first.ExtensionTypes[^1]);
        }

        [Fact]
        public async Task No_Server_Name_For_An_Address()
        {
            var sent = await Send(Mirror(Capture("chrome"), true), "127.0.0.1");

            Assert.False(sent.HasServerNameExtension);
            Assert.DoesNotContain((ushort) 0, sent.ExtensionTypes);
        }

        [Fact]
        public async Task Alpn_Is_What_The_Client_Offers_Among_What_The_Connection_Can_Speak()
        {
            var mirror = Mirror(Capture("chrome"), true);

            var both = await Send(mirror);
            var http11Only = await Send(mirror, applicationProtocols: new() { SslApplicationProtocol.Http11 });

            Assert.Equal(Alpn("h2", "http/1.1").Skip(6), both.AlpnProtocols);
            Assert.Equal(Alpn("http/1.1").Skip(6), http11Only.AlpnProtocols);
        }

        [Fact]
        public async Task No_Alpn_For_A_Client_That_Sent_None()
        {
            var client = Capture("openssl-s-client");

            Assert.Empty(client.AlpnProtocols);

            var sent = await Send(Mirror(client, true));

            Assert.DoesNotContain((ushort) 16, sent.ExtensionTypes);
        }

        [Fact]
        public async Task A_Forced_Tls_Version_Wins_Over_The_Versions_Of_The_Client()
        {
            var sent = await Send(Mirror(Capture("chrome"), false), enabledSslProtocols: SslProtocols.Tls12);

            // The engine only writes supported_versions to offer TLS 1.3.
            Assert.DoesNotContain((ushort) 0x0304, UInt16s(sent.SupportedVersions));
            Assert.Equal(0x0303, sent.LegacyVersion);
        }

        [Fact]
        public async Task A_Client_That_Shuffles_Its_Extensions_Gets_Them_Shuffled()
        {
            var client = Capture("chrome");
            var mirror = Mirror(client, true);

            client.MarkExtensionOrderVaries();

            var orders = new HashSet<string>();

            for (var i = 0; i < 4; i++) {
                var sent = await Send(mirror);

                Assert.Equal(
                    client.Extensions.ToArray().OrderBy(t => t),
                    sent.ExtensionTypes.Select(TlsExtensionTypes.NormalizeGrease).OrderBy(t => t));

                orders.Add(string.Join("-", sent.ExtensionTypes));
            }

            Assert.True(orders.Count > 1);
        }

        [Fact]
        public async Task Padding_Is_Sized_For_The_ClientHello_It_Ends_Up_In()
        {
            // A client small enough for its ClientHello to need padding.
            var client = TlsClientHelloFingerprintTests.Create(Handshake(Body(
                Concat(
                    ServerName("example.com"),
                    SupportedGroups(0x001D, 0x0017),
                    SignatureAlgorithms(0x0403, 0x0804, 0x0401),
                    Alpn("h2", "http/1.1"),
                    SupportedVersions(0x0304, 0x0303),
                    KeyShare(0x22, (0x001D, 32), (0x0017, 65)),
                    Extension(45, 0x01, 0x01),
                    Extension(21, new byte[100])),
                new ushort[] { 0x1301, 0x1302, 0xC02F, 0xC030 })));

            var records = await UpstreamHelloRecorder.Record(Mirror(client, true));
            var handshake = UpstreamHelloRecorder.Handshake(records);

            Assert.Equal(512, handshake.Length);
            Assert.Equal(client.Ja4, UpstreamHelloRecorder.Fingerprint(records).Ja4);
        }

        [Fact]
        public async Task A_Compression_Method_Reaches_The_Wire_With_An_Exact_Mirror_Only()
        {
            var client = TlsClientHelloFingerprintTests.Create(Handshake(Body(
                Concat(ServerName("example.com"), SupportedVersions(0x0303)),
                new ushort[] { 0xC02F, 0xC030 },
                compressionMethods: new byte[] { 0x01, 0x00 })));

            Assert.Equal(new byte[] { 0x01, 0x00 }, (await Send(Mirror(client, true))).CompressionMethods);
            Assert.Equal(new byte[] { 0x00 }, (await Send(Mirror(client, false))).CompressionMethods);
        }

        [Fact]
        public async Task A_Mirror_Takes_Precedence_Over_A_Fingerprint()
        {
            var client = Capture("node-tls");

            var settings = new AdvancedTlsSettings {
                ClientHelloMirror = Mirror(client, true),
                TlsFingerPrint = TlsFingerPrint.ParseFromJa3("771,4865-4866-49195,0-23-65281-10-11-35-16-13-51-45-43,29-23,0")
            };

            var sent = UpstreamHelloRecorder.Fingerprint(await UpstreamHelloRecorder.Record(settings));

            Assert.Equal(client.Ja4, sent.Ja4);
        }

        [Fact]
        public async Task A_Mirror_With_Nothing_To_Send_Leaves_The_ClientHello_Of_Fluxzy()
        {
            var own = UpstreamHelloRecorder.Fingerprint(await UpstreamHelloRecorder.Record(new AdvancedTlsSettings()));

            var sent = UpstreamHelloRecorder.Fingerprint(await UpstreamHelloRecorder.Record(
                new AdvancedTlsSettings { ClientHelloMirror = ClientHelloMirror.NoClientHello }));

            Assert.Equal(own.Ja4, sent.Ja4);
            Assert.NotEqual(Capture("chrome").Ja4, sent.Ja4);
        }
    }
}
