// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Linq;
using Fluxzy.Clients.H2.Encoder;
using Fluxzy.Clients.H2.Encoder.HPack;
using Fluxzy.Clients.H2.Encoder.Utils;
using Xunit;

namespace Fluxzy.Tests.UnitTests.HPack
{
    public class HPackEncodingProfileTests
    {
        /// <summary>
        ///     The header blocks of three requests Chrome 159 sent on one connection: a
        ///     navigation, a fetch GET and a fetch POST.
        /// </summary>
        private static readonly string[] ChromeHeaderBlocks = {
            "82418aa0e41d139d09b8fb4d3387048562535884ff40874148b1275ad1ffb8fe711cf350552f4f61e92ff3f7de0fe42dbffc" +
            "fd29fce93a5887fbbb60ea93f9fbef07f2f7f3f4a7f37a7b0f49ada7f9fbef07f216dffe7f408b4148b1275ad1ad49e33505" +
            "023f30408d4148b1275ad1ad5d034ca7b29f07224c696e7578224092b6b9ac1c8558d520a4b6c2ad617b5a54251f01317ad3" +
            "d07f66a281b0dae053fafc087ed4ce6aadf2a7979c89c6bfb521aeba0bc8b1e632586d975765c53facd8f7e8cff4a506ea55" +
            "31149d4ffda98ca39282a117a7b0f49580b6fae05c0b814dc394761986d975765c53ec497ca589d34d1f43aeba0c41a4c7a9" +
            "8f33a69a3fdf9a68fa1d75d0620d263d4c79a68fbed00177fe8d48e62b1d3cd1f46a4731581f734bf46a473158f058ebfa35" +
            "2398ac0ebaa6faf963e7efb4005defa1d75d0620d263d4c20d35459162f924e3aa62fdf782367efb4005dd408a4148b4a549" +
            "275906497f83a8f517408a4148b4a549275a93c85f86a87dcd30d25f408a4148b4a549275ad416cf023f31408a4148b4a549" +
            "275a42a13f8690e4b692d49f50929bd9abfa5242cb40d25fa523b3e94f684c9f518b2d4b70ddf45abefb4005df4086aec31e" +
            "c327d785b6007d286f",
            "82cb870489610521ea93fcf3007fc8c6cac953032a2f2a7f068840e92ac7b0d31aaf7f068321ec477f05842d35a7d773949d" +
            "29ad1718628390744e7426e3ed34cb129ac427c5c47f0485b600fd286f",
            "83d187048561339ac93f5c0131cfcdd15f92497ca58ae819aafb24e3b1054c1c37e159efd1c540853d8698d57f909d29ad17" +
            "18628390744e7426e3ed34cfc5c4c3c2c9c8c1"
        };

        /// <summary>
        ///     The same three requests, sent by Firefox 162.
        /// </summary>
        private static readonly string[] FirefoxHeaderBlocks = {
            "82058562535884ff418aa0e41d139d09b8fb4d33877ab5d07f66a281b0dae053fafc087ed4ce6aadf2a7979c89c6bed4b3bd" +
            "c0b825c1fda988a4ea76040080010054c26b0b29fcb01704b83f53b0497ca589d34d1f43aeba0c41a4c7a98f33a69a3fdf9a" +
            "68fa1d75d0620d263d4c79a68fbed00177febe58f9fbed00177b518b2d4b70ddf45abefb4005df50929bd9abfa5242cb40d2" +
            "5fa523b3e94f684c9f4092b6b9ac1c8558d520a4b6c2ad617b5a54251f810f408a4148b4a549275a42a13f8690e4b692d49f" +
            "408a4148b4a549275a93c85f86a87dcd30d25f408a4148b4a549275906497f83a8f5174086aec31ec327d785b6007d286f40" +
            "82497f864d833505b11f",
            "820589610521ea93fcf3007fc887c77f0783f963e7c6c573949d29ad1718628390744e7426e3ed34cb129ac4277f05842d35" +
            "a7d77f058321ec477f058840e92ac7b0d31aafc3",
            "83058561339ac93fcd87ccc2cac9c15f92497ca58ae819aafb24e3b1054c1c37e159ef5c810f40853d8698d57f909d29ad17" +
            "18628390744e7426e3ed34cfc3c2c1c6"
        };

        private static HPackEncoder CreateEncoder()
        {
            return new HPackEncoder(new EncodingContext(ArrayPoolMemoryProvider<char>.Default),
                primitiveOperation: new PrimitiveOperation(new HuffmanCodec()));
        }

        private static HPackDecoder CreateDecoder(HPackEncodingProfile? profile = null)
        {
            var memoryProvider = ArrayPoolMemoryProvider<char>.Default;

            return new HPackDecoder(new DecodingContext(default, memoryProvider),
                memoryProvider: memoryProvider, primitiveOperation: new PrimitiveOperation(new HuffmanCodec())) {
                EncodingProfile = profile,
                ReadsPseudoHeaderOrder = true
            };
        }

        private static HPackEncodingProfile Profile(params (string Name, HPackIndexing Indexing)[] names)
        {
            var profile = new HPackEncodingProfile();

            foreach (var (name, indexing) in names) {
                profile.Observe(name.AsMemory(), indexing);
            }

            return profile;
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Requests_AreCompressed_ByteForByte_AsTheClientDid(bool firefox)
        {
            var profile = new HPackEncodingProfile();
            var decoder = CreateDecoder(profile);
            var encoder = CreateEncoder();
            var text = new char[8192];
            var buffer = new byte[8192];

            foreach (var block in firefox ? FirefoxHeaderBlocks : ChromeHeaderBlocks) {
                var original = Convert.FromHexString(block);
                var request = decoder.Decode(original, text).ToString();

                var encoded = encoder.Encode(
                    request.AsMemory(), buffer, true, decoder.PseudoHeaderOrder, profile).ToArray();

                Assert.Equal(block, Convert.ToHexString(encoded).ToLowerInvariant());
            }

            Assert.Equal(firefox, profile.RefersToLastName);
            Assert.Equal(firefox ? HPackHuffman.WhenNotLonger : HPackHuffman.WhenShorter, profile.Huffman);

            Assert.True(encoder.Context.DynContent().Select(s => s.ToString().ToLowerInvariant())
                               .SequenceEqual(decoder.Context.DynContent().Select(s => s.ToString().ToLowerInvariant())));
        }

        [Theory]
        [InlineData(true, 3, 3, (byte) HPackHuffman.WhenNotLonger)]
        [InlineData(true, 3, 4, (byte) HPackHuffman.Always)]
        [InlineData(true, 3, 2, (byte) HPackHuffman.WhenShorter)]
        [InlineData(false, 3, 2, (byte) HPackHuffman.Never)]
        [InlineData(false, 3, 3, (byte) HPackHuffman.WhenShorter)]
        [InlineData(false, 3, 4, (byte) HPackHuffman.WhenShorter)]
        public void Profile_LearnsWhenTheClientUsesHuffman(bool huffman, int length, int huffmanLength, byte expected)
        {
            var profile = new HPackEncodingProfile();

            profile.ObserveString(huffman, length, huffmanLength);

            Assert.Equal((HPackHuffman) expected, profile.Huffman);
        }

        [Fact]
        public void Strings_AreWritten_AsThePolicySays()
        {
            var buffer = new byte[64];
            var operation = new PrimitiveOperation(new HuffmanCodec());

            Assert.Equal(0x03, operation.WriteString("*/*", buffer, HPackHuffman.WhenShorter)[0]);
            Assert.Equal(0x83, operation.WriteString("*/*", buffer, HPackHuffman.WhenNotLonger)[0]);
            Assert.Equal(0x04, operation.WriteString("~~~~", buffer, HPackHuffman.WhenNotLonger)[0]);
            Assert.True((operation.WriteString("~~~~", buffer, HPackHuffman.Always)[0] & 0x80) != 0);
            Assert.Equal(0x06, operation.WriteString("accept", buffer, HPackHuffman.Never)[0]);
            Assert.Equal(operation.WriteString("accept", buffer, HPackHuffman.WhenShorter).Length - 1,
                operation.GetHuffmanLength("accept"));
        }

        [Fact]
        public void Decoder_LearnsWhatTheClientDoesWithEachName()
        {
            var profile = new HPackEncodingProfile();
            var decoder = CreateDecoder(profile);

            decoder.Decode(Convert.FromHexString(ChromeHeaderBlocks[0]), new char[8192]);

            Assert.True(profile.TryGet(":authority".AsMemory(), out var indexing));
            Assert.Equal(HPackIndexing.Incremental, indexing);

            Assert.True(profile.TryGet(":path".AsMemory(), out indexing));
            Assert.Equal(HPackIndexing.None, indexing);

            Assert.True(profile.TryGet("Sec-CH-UA-Platform".AsMemory(), out indexing));
            Assert.Equal(HPackIndexing.Incremental, indexing);

            Assert.True(profile.TryGet("priority".AsMemory(), out indexing));
            Assert.Equal(HPackIndexing.Incremental, indexing);

            // Sent as indexed fields of the static table: nothing to learn
            Assert.False(profile.TryGet(":method".AsMemory(), out _));
            Assert.False(profile.TryGet(":scheme".AsMemory(), out _));
        }

        [Fact]
        public void Decoder_LearnsNeverIndexed()
        {
            var profile = new HPackEncodingProfile();
            var decoder = CreateDecoder(profile);
            var encoder = CreateEncoder();
            var buffer = new byte[1024];

            var encoded = encoder.Encode(
                "GET / HTTP/1.1\r\nHost: a.b\r\nauthorization: secret\r\nx-token: secret\r\n\r\n".AsMemory(),
                buffer, true, default,
                Profile(("authorization", HPackIndexing.Never), ("x-token", HPackIndexing.Never)));

            decoder.Decode(encoded, new char[1024]);

            Assert.True(profile.TryGet("authorization".AsMemory(), out var indexing));
            Assert.Equal(HPackIndexing.Never, indexing);
            Assert.True(profile.TryGet("x-token".AsMemory(), out indexing));
            Assert.Equal(HPackIndexing.Never, indexing);
        }

        [Theory]
        [InlineData(0, 0x40, true)]
        [InlineData(1, 0x00, false)]
        [InlineData(2, 0x10, false)]
        public void Encoder_AppliesTheProfile(byte kind, byte prefix, bool saved)
        {
            var indexing = (HPackIndexing) kind;

            var encoder = CreateEncoder();
            var decoder = CreateDecoder();
            var buffer = new byte[1024];
            var text = new char[1024];

            const string request = "GET / HTTP/1.1\r\nHost: a.b\r\nx-custom: value\r\n\r\n";

            var encoded = encoder.Encode(
                request.AsMemory(), buffer, true, default,
                Profile((":authority", HPackIndexing.None), ("x-custom", indexing))).ToArray();

            // :method, :scheme, :path indexed, :authority without indexing: 0x01, length, "a.b"
            Assert.Equal(0x01, encoded[3]);
            Assert.Equal(prefix, encoded[8]);
            Assert.Equal(request, decoder.Decode(encoded, text).ToString(), true);
            Assert.Equal(saved ? 1 : 0, encoder.Context.DynContent().Length);
            Assert.Equal(saved ? 1 : 0, decoder.Context.DynContent().Length);
        }

        [Fact]
        public void Encoder_NeverRefersToAnEntry_ForANeverIndexedName()
        {
            var encoder = CreateEncoder();
            var buffer = new byte[1024];

            const string request = "GET / HTTP/1.1\r\nHost: a.b\r\nx-token: secret\r\n\r\n";

            var first = encoder.Encode(
                request.AsMemory(), buffer, true, default, Profile(("x-token", HPackIndexing.Incremental))).Length;

            var second = encoder.Encode(
                request.AsMemory(), buffer, true, default, Profile(("x-token", HPackIndexing.Never))).ToArray();

            // The name comes from the dynamic table, the value is written again
            Assert.Equal(4 + 1 + 1 + 5, second.Length);
            Assert.Equal(0x10 | 0x0F, second[4]);
            Assert.True(second.Length < first);
        }

        [Fact]
        public void Encoder_FallsBackToItsOwnList_ForANameTheClientNeverSent()
        {
            var withProfile = CreateEncoder();
            var withoutProfile = CreateEncoder();
            var buffer = new byte[1024];

            const string request =
                "GET / HTTP/1.1\r\nHost: a.b\r\nuser-agent: fluxzy\r\nx-added-by-rule: 1\r\n\r\n";

            var expected = withoutProfile.Encode(request.AsMemory(), buffer).ToArray();

            var actual = withProfile.Encode(
                request.AsMemory(), buffer, true, default, Profile(("x-other", HPackIndexing.Never))).ToArray();

            Assert.Equal(expected, actual);
        }

        [Fact]
        public void Profile_KeepsTheLastObservation_AndStopsLearningWhenFull()
        {
            var profile = new HPackEncodingProfile();

            profile.Observe("Cookie".AsMemory(), HPackIndexing.Incremental);
            profile.Observe("cookie".AsMemory(), HPackIndexing.Never);

            Assert.Equal(1, profile.Count);
            Assert.True(profile.TryGet("COOKIE".AsMemory(), out var indexing));
            Assert.Equal(HPackIndexing.Never, indexing);

            for (var i = 0; i < HPackEncodingProfile.MaxNameCount + 10; i++) {
                profile.Observe($"x-{i}".AsMemory(), HPackIndexing.None);
            }

            Assert.Equal(HPackEncodingProfile.MaxNameCount, profile.Count);

            profile.Observe("cookie".AsMemory(), HPackIndexing.None);

            Assert.True(profile.TryGet("cookie".AsMemory(), out indexing));
            Assert.Equal(HPackIndexing.None, indexing);
        }
    }
}
