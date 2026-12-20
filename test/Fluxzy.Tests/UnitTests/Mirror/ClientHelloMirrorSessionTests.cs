// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Fluxzy.Clients.Ssl.Mirror;
using Fluxzy.Core.ClientHello;
using Fluxzy.Tests.UnitTests.ClientHello;
using Xunit;
using static Fluxzy.Tests.UnitTests.ClientHello.ClientHelloBytes;

namespace Fluxzy.Tests.UnitTests.Mirror
{
    /// <summary>
    ///     What is drawn again for each upstream connection, and how the extensions are laid
    ///     out on the wire.
    /// </summary>
    public class ClientHelloMirrorSessionTests
    {
        private static readonly byte[] EngineContent = { 0xEE };

        /// <summary>
        ///     GREASE, 0 (engine), 5 (fixed), 43 (engine), 4832 (fixed), 21 (padding), GREASE.
        /// </summary>
        private static TlsClientHelloFingerprint Client(bool withPadding = true)
        {
            return TlsClientHelloFingerprintTests.Create(Handshake(Body(
                Concat(
                    Extension(0x3A3A),
                    ServerName("example.com"),
                    Extension(5, 0x01, 0x00, 0x00, 0x00, 0x00),
                    SupportedVersions(0x6A6A, 0x0304, 0x0303),
                    Extension(4832, 0x00, 0x00),
                    withPadding ? Extension(21, new byte[7]) : Array.Empty<byte>(),
                    Extension(0x8A8A, 0x00)),
                new ushort[] { 0x2A2A, 0x1301, 0xC02F })));
        }

        private static ClientHelloMirrorSession Session(TlsClientHelloFingerprint fingerprint, int seed = 1)
        {
            return new ClientHelloMirrorSession(
                ClientHelloMirror.Create(fingerprint, new FakeTlsEngine(), false), new Random(seed));
        }

        /// <summary>
        ///     What an engine hands over: its own extensions, plus one the client never sent.
        /// </summary>
        private static Dictionary<int, byte[]> EngineExtensions()
        {
            return new Dictionary<int, byte[]> {
                [0] = EngineContent,
                [22] = Array.Empty<byte>(),
                [43] = EngineContent
            };
        }

        private static List<(int Type, byte[] Payload)> Write(
            ClientHelloMirrorSession session, IDictionary<int, byte[]> extensions, int precedingLength = 600)
        {
            using var output = new MemoryStream();

            session.WriteExtensions(output, extensions, precedingLength);

            var block = output.ToArray();
            var declared = (block[0] << 8) | block[1];

            Assert.Equal(block.Length - 2, declared);

            var result = new List<(int, byte[])>();
            var reader = new TlsVectorReader(block.AsSpan(2));

            while (reader.TryReadUInt16(out var type)) {
                Assert.True(reader.TryReadVector16(out var payload));
                result.Add((type, payload.ToArray()));
            }

            return result;
        }

        private static bool IsGrease(int value)
        {
            return TlsExtensionTypes.IsGrease((ushort) value);
        }

        [Fact]
        public void A_Mirror_With_Nothing_To_Send_Has_No_Session()
        {
            Assert.Throws<ArgumentException>(() => new ClientHelloMirrorSession(ClientHelloMirror.NoClientHello));
        }

        [Fact]
        public void Cipher_Suites_Keep_Their_Order_With_A_Grease_Value_Of_The_Connection()
        {
            var session = Session(Client());

            Assert.Equal(3, session.CipherSuites.Length);
            Assert.True(IsGrease(session.CipherSuites[0]));
            Assert.Equal(new[] { 0x1301, 0xC02F }, session.CipherSuites.Skip(1));
        }

        [Fact]
        public void Extensions_Keep_The_Order_Of_The_Client_With_Two_Distinct_Grease_Types()
        {
            for (var seed = 0; seed < 64; seed++) {
                var types = Session(Client(), seed).ExtensionTypes.ToArray();

                Assert.Equal(7, types.Length);
                Assert.True(IsGrease(types[0]));
                Assert.True(IsGrease(types[^1]));
                Assert.NotEqual(types[0], types[^1]);
                Assert.Equal(new[] { 0, 5, 43, 4832, 21 }, types.Skip(1).Take(5));
            }
        }

        [Fact]
        public void Grease_Values_Change_From_One_Connection_To_The_Next()
        {
            var fingerprint = Client();
            var ciphers = new HashSet<int>();
            var extensions = new HashSet<int>();

            for (var seed = 0; seed < 64; seed++) {
                var session = Session(fingerprint, seed);

                ciphers.Add(session.CipherSuites[0]);
                extensions.Add(session.ExtensionTypes.First());
            }

            Assert.True(ciphers.Count > 4);
            Assert.True(extensions.Count > 4);
        }

        [Fact]
        public void Apply_Turns_The_Extensions_Of_The_Engine_Into_Those_Of_The_Client()
        {
            var session = Session(Client());
            var types = session.ExtensionTypes.ToArray();
            var extensions = EngineExtensions();

            session.Apply(extensions);

            // 22 is not from the client. Padding is not known before the ClientHello is written.
            Assert.Equal(
                new[] { types[0], 0, 5, 43, 4832, types[^1] }.OrderBy(t => t),
                extensions.Keys.OrderBy(t => t));

            Assert.Same(EngineContent, extensions[0]);
            Assert.Same(EngineContent, extensions[43]);
            Assert.Equal(new byte[] { 0x01, 0x00, 0x00, 0x00, 0x00 }, extensions[5]);
            Assert.Equal(new byte[] { 0x00, 0x00 }, extensions[4832]);

            // As the clients that send GREASE: empty first, then one byte.
            Assert.Empty(extensions[types[0]]);
            Assert.Equal(new byte[] { 0x00 }, extensions[types[^1]]);
        }

        [Fact]
        public void Extensions_Are_Written_In_The_Order_Of_The_Client()
        {
            var session = Session(Client());
            var extensions = EngineExtensions();

            session.Apply(extensions);

            var written = Write(session, extensions);

            Assert.Equal(session.ExtensionTypes, written.Select(w => w.Type));
            Assert.Equal(EngineContent, written[1].Payload);
            Assert.Equal(new byte[] { 0x01, 0x00, 0x00, 0x00, 0x00 }, written[2].Payload);
        }

        [Fact]
        public void An_Extension_The_Engine_Has_Nothing_For_Is_Skipped()
        {
            var session = Session(Client());
            var extensions = EngineExtensions();

            session.Apply(extensions);
            extensions.Remove(0);

            Assert.DoesNotContain(0, Write(session, extensions).Select(w => w.Type));
        }

        [Fact]
        public void An_Extension_The_Engine_Adds_Afterwards_Goes_Last()
        {
            var session = Session(Client());
            var extensions = EngineExtensions();

            session.Apply(extensions);

            // What a HelloRetryRequest makes the engine add.
            extensions[44] = new byte[] { 0x00, 0x01, 0xAA };

            var written = Write(session, extensions);

            Assert.Equal(44, written[^1].Type);
            Assert.Equal(new byte[] { 0x00, 0x01, 0xAA }, written[^1].Payload);
            Assert.Equal(session.ExtensionTypes, written.Take(written.Count - 1).Select(w => w.Type));
        }

        [Fact]
        public void The_Content_Of_The_Mirror_Wins_Over_What_The_Engine_Writes_In_Between()
        {
            var session = Session(Client());
            var extensions = EngineExtensions();

            session.Apply(extensions);
            extensions[5] = new byte[] { 0x7F };

            Assert.Equal(new byte[] { 0x01, 0x00, 0x00, 0x00, 0x00 },
                Write(session, extensions).Single(w => w.Type == 5).Payload);
        }

        [Fact]
        public void A_Grease_EncryptedClientHello_Is_Made_For_Each_Connection()
        {
            var fingerprint = TlsClientHelloFingerprintTests.Create(Hello(
                SupportedVersions(0x0304), Extension(0xFE0D, new byte[200])));

            var payloads = new List<byte[]>();

            for (var seed = 0; seed < 8; seed++) {
                var session = Session(fingerprint, seed);
                var extensions = new Dictionary<int, byte[]> { [43] = EngineContent };

                session.Apply(extensions);

                var payload = extensions[0xFE0D];

                // outer, HKDF-SHA256, AES-128-GCM, config id, 32 bytes of key, payload.
                Assert.Equal(new byte[] { 0x00, 0x00, 0x01, 0x00, 0x01 }, payload.Take(5));
                Assert.Equal(new byte[] { 0x00, 0x20 }, payload.Skip(6).Take(2));

                var payloadLength = (payload[40] << 8) | payload[41];

                Assert.Contains(payloadLength, new[] { 144, 176, 208, 240 });
                Assert.Equal(42 + payloadLength, payload.Length);

                payloads.Add(payload);
            }

            Assert.Equal(8, payloads.Select(Convert.ToHexString).Distinct().Count());
        }

        [Theory]
        [InlineData(100, 1)]
        [InlineData(255, 1)]
        [InlineData(256, 252)]
        [InlineData(400, 108)]
        [InlineData(507, 1)]
        [InlineData(508, 1)]
        [InlineData(511, 1)]
        [InlineData(512, 1)]
        [InlineData(2000, 1)]
        public void Padding_Is_Sized_As_Browsers_Do_And_Never_Dropped(int unpaddedLength, int expected)
        {
            Assert.Equal(expected, ClientHelloMirrorSession.GetPaddingLength(unpaddedLength));
        }

        /// <summary>
        ///     The extensions of <see cref="Client" /> take 36 bytes without padding.
        /// </summary>
        [Theory]
        [InlineData(120, 161)]
        [InlineData(300, 512)]
        [InlineData(460, 512)]
        [InlineData(480, 521)]
        public void Padding_Brings_A_ClientHello_Between_256_And_511_Bytes_To_512(
            int precedingLength, int expectedLength)
        {
            var session = Session(Client());
            var extensions = EngineExtensions();

            session.Apply(extensions);

            using var output = new MemoryStream();

            session.WriteExtensions(output, extensions, precedingLength);

            Assert.Equal(expectedLength, precedingLength + (int) output.Length);

            var padding = Write(session, extensions, precedingLength).Single(w => w.Type == 21).Payload;

            Assert.All(padding, b => Assert.Equal(0, b));
        }

        [Fact]
        public void No_Padding_For_A_Client_That_Sent_None()
        {
            var session = Session(Client(false));
            var extensions = EngineExtensions();

            session.Apply(extensions);

            Assert.DoesNotContain(21, Write(session, extensions, 300).Select(w => w.Type));
        }

        [Fact]
        public void Extensions_Are_Shuffled_For_A_Client_That_Shuffles()
        {
            var fingerprint = Client();
            var reference = Session(fingerprint).ExtensionTypes.Skip(1).Take(5).ToArray();

            fingerprint.MarkExtensionOrderVaries();

            var orders = new HashSet<string>();

            for (var seed = 0; seed < 64; seed++) {
                var types = Session(fingerprint, seed).ExtensionTypes.ToArray();

                // GREASE stays at both ends and padding where it was.
                Assert.True(IsGrease(types[0]));
                Assert.True(IsGrease(types[^1]));
                Assert.Equal(21, types[5]);
                Assert.Equal(reference.OrderBy(t => t), types.Skip(1).Take(5).OrderBy(t => t));

                orders.Add(string.Join("-", types.Skip(1).Take(4)));
            }

            // Four extensions move: 24 orders, most of them reached in 64 draws.
            Assert.True(orders.Count > 12);
        }

        [Fact]
        public void A_Shuffled_Extension_Keeps_Its_Content()
        {
            var fingerprint = Client();

            fingerprint.MarkExtensionOrderVaries();

            for (var seed = 0; seed < 16; seed++) {
                var session = Session(fingerprint, seed);
                var extensions = EngineExtensions();

                session.Apply(extensions);

                var written = Write(session, extensions);

                Assert.Equal(new byte[] { 0x01, 0x00, 0x00, 0x00, 0x00 }, written.Single(w => w.Type == 5).Payload);
                Assert.Equal(new byte[] { 0x00, 0x00 }, written.Single(w => w.Type == 4832).Payload);
                Assert.Equal(EngineContent, written.Single(w => w.Type == 0).Payload);
                Assert.Equal(EngineContent, written.Single(w => w.Type == 43).Payload);
            }
        }
    }
}
