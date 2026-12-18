// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Fluxzy.Core.ClientHello;
using Xunit;
using static Fluxzy.Tests.UnitTests.ClientHello.ClientHelloBytes;

namespace Fluxzy.Tests.UnitTests.ClientHello
{
    public class ClientHelloFingerprintCacheTests
    {
        private static TlsClientHelloFingerprint GetOrAdd(ClientHelloFingerprintCache cache, byte[] handshake)
        {
            Assert.Equal(ClientHelloParseStatus.Success, ClientHelloParser.TryParse(handshake, out var view));

            return cache.GetOrAdd(view);
        }

        /// <summary>
        ///     A ClientHello shaped like the one of a browser, where everything a client changes
        ///     from one connection to the next is a parameter.
        /// </summary>
        private static byte[] BrowserHello(
            byte seed = 1, string host = "example.com", ushort grease = 0x2A2A, int paddingLength = 0,
            bool shuffle = false, ushort[]? cipherSuites = null, string[]? alpn = null,
            byte[]? compressCertificate = null, byte[]? echPayload = null)
        {
            var extensions = new List<byte[]> {
                Extension(grease),
                ServerName(host),
                Extension(23),
                Extension(65281, 0x00),
                SupportedGroups(grease, 0x11EC, 0x001D, 0x0017),
                EcPointFormats(0x00),
                Extension(TlsExtensionTypes.SessionTicket, Enumerable.Repeat(seed, seed).ToArray()),
                Alpn(alpn ?? new[] { "h2", "http/1.1" }),
                Extension(5, 0x01, 0x00, 0x00, 0x00, 0x00),
                SignatureAlgorithms(0x0403, 0x0804, 0x0401),
                Extension(18),
                KeyShare(seed, (grease, 1), (0x11EC, 1216), (0x001D, 32)),
                Extension(45, 0x01, 0x01),
                SupportedVersions(grease, 0x0304, 0x0303),
                Extension(27, compressCertificate ?? new byte[] { 0x02, 0x00, 0x02 }),
                Extension(TlsExtensionTypes.EncryptedClientHello, echPayload ?? Enumerable.Repeat(seed, 300).ToArray()),
                Extension((ushort) (grease + 0x1010), 0x00)
            };

            if (paddingLength > 0)
                extensions.Add(Extension(TlsExtensionTypes.Padding, new byte[paddingLength]));

            if (shuffle)
                extensions.Reverse(1, extensions.Count - 2);

            return Handshake(Body(
                Concat(extensions.ToArray()),
                new[] { grease }.Concat(cipherSuites ?? new ushort[] { 0x1301, 0x1302, 0xC02F }).ToArray(),
                random: Enumerable.Repeat(seed, 32).ToArray(),
                sessionId: Enumerable.Repeat(seed, 32).ToArray()));
        }

        [Fact]
        public void Same_Hello_Gives_The_Same_Instance()
        {
            var cache = new ClientHelloFingerprintCache();

            Assert.Same(GetOrAdd(cache, BrowserHello()), GetOrAdd(cache, BrowserHello()));
            Assert.Equal(1, cache.Count);
        }

        [Fact]
        public void What_Changes_At_Each_Connection_Does_Not_Change_The_Instance()
        {
            var cache = new ClientHelloFingerprintCache();
            var reference = GetOrAdd(cache, BrowserHello());

            // Random, session id, session ticket, key share values and ECH payload.
            Assert.Same(reference, GetOrAdd(cache, BrowserHello(seed: 9)));
            Assert.Same(reference, GetOrAdd(cache, BrowserHello(host: "another-host.example.org")));
            Assert.Same(reference, GetOrAdd(cache, BrowserHello(grease: 0xBABA)));
            Assert.Same(reference, GetOrAdd(cache, BrowserHello(echPayload: new byte[10])));
            Assert.Equal(1, cache.Count);
            Assert.False(reference.ExtensionOrderVaries);
        }

        [Fact]
        public void Padding_Length_Does_Not_Change_The_Instance()
        {
            var cache = new ClientHelloFingerprintCache();

            Assert.Same(GetOrAdd(cache, BrowserHello(paddingLength: 10)), GetOrAdd(cache, BrowserHello(paddingLength: 200)));
        }

        [Fact]
        public void Padding_Presence_Changes_The_Instance()
        {
            var cache = new ClientHelloFingerprintCache();

            Assert.NotSame(GetOrAdd(cache, BrowserHello()), GetOrAdd(cache, BrowserHello(paddingLength: 10)));
        }

        [Fact]
        public void Shuffled_Extensions_Give_The_Same_Instance_And_Raise_The_Flag()
        {
            var cache = new ClientHelloFingerprintCache();
            var reference = GetOrAdd(cache, BrowserHello());
            var order = reference.Extensions.ToArray();
            var ja4 = reference.Ja4;

            Assert.False(reference.ExtensionOrderVaries);

            Assert.Same(reference, GetOrAdd(cache, BrowserHello(shuffle: true)));

            Assert.True(reference.ExtensionOrderVaries);
            Assert.Equal(1, cache.Count);

            // The instance still describes the first ClientHello.
            Assert.Equal(order, reference.Extensions.ToArray());
            Assert.Equal(ja4, reference.Ja4);
        }

        [Fact]
        public void Shuffled_Extensions_Seen_First_Give_The_Same_Result()
        {
            var cache = new ClientHelloFingerprintCache();
            var reference = GetOrAdd(cache, BrowserHello(shuffle: true));

            Assert.Same(reference, GetOrAdd(cache, BrowserHello()));
            Assert.True(reference.ExtensionOrderVaries);
        }

        public static TheoryData<string, byte[]> DifferentShapes => new() {
            { "one more cipher", BrowserHello(cipherSuites: new ushort[] { 0x1301, 0x1302, 0xC02F, 0xC030 }) },
            { "ciphers in another order", BrowserHello(cipherSuites: new ushort[] { 0x1302, 0x1301, 0xC02F }) },
            { "another ALPN list", BrowserHello(alpn: new[] { "http/1.1" }) },
            { "ALPN in another order", BrowserHello(alpn: new[] { "http/1.1", "h2" }) },
            { "another opaque payload", BrowserHello(compressCertificate: new byte[] { 0x02, 0x00, 0x01 }) }
        };

        [Theory]
        [MemberData(nameof(DifferentShapes))]
        public void What_Describes_The_Client_Changes_The_Instance(string description, byte[] handshake)
        {
            Assert.NotNull(description);

            var cache = new ClientHelloFingerprintCache();

            Assert.NotSame(GetOrAdd(cache, BrowserHello()), GetOrAdd(cache, handshake));
            Assert.Equal(2, cache.Count);
        }

        [Fact]
        public void Lists_In_Another_Order_Change_The_Instance()
        {
            var cache = new ClientHelloFingerprintCache();

            var instances = new[] {
                GetOrAdd(cache, Hello(SupportedGroups(0x001D, 0x0017))),
                GetOrAdd(cache, Hello(SupportedGroups(0x0017, 0x001D))),
                GetOrAdd(cache, Hello(SignatureAlgorithms(0x0403, 0x0804))),
                GetOrAdd(cache, Hello(SignatureAlgorithms(0x0804, 0x0403))),
                GetOrAdd(cache, Hello(SupportedVersions(0x0304, 0x0303))),
                GetOrAdd(cache, Hello(SupportedVersions(0x0303, 0x0304))),
                GetOrAdd(cache, Hello(KeyShare(1, (0x001D, 32), (0x0017, 65)))),
                GetOrAdd(cache, Hello(KeyShare(1, (0x0017, 65), (0x001D, 32)))),
                GetOrAdd(cache, Hello(EcPointFormats(0x00, 0x01))),
                GetOrAdd(cache, Hello(EcPointFormats(0x01, 0x00)))
            };

            Assert.Equal(instances.Length, instances.Distinct().Count());
        }

        [Fact]
        public void Legacy_Version_And_Compression_Methods_Change_The_Instance()
        {
            var cache = new ClientHelloFingerprintCache();

            var instances = new[] {
                GetOrAdd(cache, Handshake(Body(null))),
                GetOrAdd(cache, Handshake(Body(null, legacyVersion: 0x0301))),
                GetOrAdd(cache, Handshake(Body(null, compressionMethods: new byte[] { 0x01, 0x00 }))),
                GetOrAdd(cache, Handshake(Body(Array.Empty<byte>(), compressionMethods: Array.Empty<byte>())))
            };

            Assert.Equal(instances.Length, instances.Distinct().Count());
        }

        [Fact]
        public void Lists_That_Read_The_Same_Once_Flattened_Are_Not_Confused()
        {
            // The same bytes, cut differently between two neighbouring lists.
            var cache = new ClientHelloFingerprintCache();

            var first = GetOrAdd(cache, Hello(Extension(0x7777, 0x01, 0x02), Extension(0x7778)));
            var second = GetOrAdd(cache, Hello(Extension(0x7777, 0x01), Extension(0x7778, 0x02)));
            var third = GetOrAdd(cache, Hello(Extension(0x7777), Extension(0x7778, 0x01, 0x02)));

            Assert.Equal(3, new[] { first, second, third }.Distinct().Count());
        }

        [Fact]
        public void Oversized_Opaque_Payload_Does_Not_Change_The_Instance()
        {
            var cache = new ClientHelloFingerprintCache();
            var length = TlsExtensionTypes.MaxOpaquePayloadLength + 1;

            var first = GetOrAdd(cache, Hello(Extension(0x7777, Enumerable.Repeat((byte) 1, length).ToArray())));
            var second = GetOrAdd(cache, Hello(Extension(0x7777, Enumerable.Repeat((byte) 2, length + 50).ToArray())));

            Assert.Same(first, second);
        }

        [Fact]
        public void Opaque_Payload_At_Limit_Changes_The_Instance()
        {
            var cache = new ClientHelloFingerprintCache();
            var length = TlsExtensionTypes.MaxOpaquePayloadLength;

            var first = GetOrAdd(cache, Hello(Extension(0x7777, Enumerable.Repeat((byte) 1, length).ToArray())));
            var second = GetOrAdd(cache, Hello(Extension(0x7777, Enumerable.Repeat((byte) 2, length).ToArray())));

            Assert.NotSame(first, second);
        }

        [Fact]
        public void Large_Hello_Gives_The_Same_Instance_Too()
        {
            var cache = new ClientHelloFingerprintCache();
            byte[] Large(byte seed) => BrowserHello(seed, paddingLength: 6000);

            Assert.Same(GetOrAdd(cache, Large(1)), GetOrAdd(cache, Large(2)));
            Assert.Equal(1, cache.Count);
        }

        [Fact]
        public void Full_Cache_Still_Returns_Correct_Fingerprints_Without_Keeping_Them()
        {
            var cache = new ClientHelloFingerprintCache(2);
            byte[] Shape(int index) => Handshake(Body(null, new[] { (ushort) (0x1300 + index) }));

            var first = GetOrAdd(cache, Shape(1));
            var second = GetOrAdd(cache, Shape(2));
            var third = GetOrAdd(cache, Shape(3));
            var thirdAgain = GetOrAdd(cache, Shape(3));

            Assert.Equal(2, cache.Count);
            Assert.NotSame(third, thirdAgain);
            Assert.Equal(new ushort[] { 0x1303 }, third.CipherSuites.ToArray());
            Assert.Equal(third.Ja3, thirdAgain.Ja3);

            // What was kept before the cache was full is still served.
            Assert.Same(first, GetOrAdd(cache, Shape(1)));
            Assert.Same(second, GetOrAdd(cache, Shape(2)));
        }

        [Fact]
        public void Cache_Without_Capacity_Never_Keeps_Anything()
        {
            var cache = new ClientHelloFingerprintCache(0);

            Assert.NotSame(GetOrAdd(cache, BrowserHello()), GetOrAdd(cache, BrowserHello()));
            Assert.Equal(0, cache.Count);
        }

        [Fact]
        public void Negative_Capacity_Is_Refused()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new ClientHelloFingerprintCache(-1));
        }

        [Fact]
        public void Many_Shapes_Sharing_Buckets_Are_All_Kept_Apart()
        {
            // More shapes than buckets would allow without chaining.
            var cache = new ClientHelloFingerprintCache(600);
            byte[] Shape(int index) => Handshake(Body(null, new[] { (ushort) (0x2000 + index) }));

            var instances = Enumerable.Range(0, 600).Select(i => GetOrAdd(cache, Shape(i))).ToArray();

            Assert.Equal(600, cache.Count);
            Assert.Equal(600, instances.Distinct().Count());

            for (var i = 0; i < instances.Length; i++) {
                Assert.Same(instances[i], GetOrAdd(cache, Shape(i)));
                Assert.Equal((ushort) (0x2000 + i), instances[i].CipherSuites[0]);
            }
        }

        [Fact]
        public void Concurrent_Callers_Get_A_Single_Instance_Per_Shape()
        {
            const int shapeCount = 32;
            const int callers = 64;

            var cache = new ClientHelloFingerprintCache();
            var results = new TlsClientHelloFingerprint[callers][];

            Parallel.For(0, callers, new ParallelOptions { MaxDegreeOfParallelism = callers }, caller => {
                var mine = new TlsClientHelloFingerprint[shapeCount];

                for (var shape = 0; shape < shapeCount; shape++) {
                    var handshake = BrowserHello(
                        (byte) (caller + 1), cipherSuites: new[] { (ushort) (0x3000 + shape) });

                    mine[shape] = GetOrAdd(cache, handshake);
                }

                results[caller] = mine;
            });

            Assert.Equal(shapeCount, cache.Count);

            for (var shape = 0; shape < shapeCount; shape++) {
                for (var caller = 1; caller < callers; caller++) {
                    Assert.Same(results[0][shape], results[caller][shape]);
                }
            }
        }

        [Theory]
        [MemberData(nameof(ClientHelloCapturesTests.AllCaptures), MemberType = typeof(ClientHelloCapturesTests))]
        public void Capture_Gives_The_Same_Instance_When_Its_Random_And_Keys_Change(string name)
        {
            var records = ClientHelloCapturesTests.ReadCapture(name);
            var handshake = records.AsSpan(ClientHelloFraming.RecordHeaderLength).ToArray();
            var cache = new ClientHelloFingerprintCache();

            var reference = GetOrAdd(cache, handshake);

            // Overwrite the random, which sits right after the handshake header and the version.
            var changed = (byte[]) handshake.Clone();
            new Random(1).NextBytes(changed.AsSpan(6, 32));

            Assert.Same(reference, GetOrAdd(cache, changed));
            Assert.Equal(1, cache.Count);
            Assert.False(reference.ExtensionOrderVaries);
            Assert.Equal(ClientHelloCapturesTests.Fingerprint(records)!.Ja4, reference.Ja4);
        }
    }
}
