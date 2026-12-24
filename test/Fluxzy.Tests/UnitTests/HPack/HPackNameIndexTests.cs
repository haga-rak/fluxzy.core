// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Linq;
using Fluxzy.Clients.H2.Encoder;
using Fluxzy.Clients.H2.Encoder.HPack;
using Fluxzy.Clients.H2.Encoder.Utils;
using Xunit;

namespace Fluxzy.Tests.UnitTests.HPack
{
    public class HPackNameIndexTests
    {
        private const string ChromeNavigation =
            "GET /first HTTP/1.1\r\n" +
            "Host: localhost:9443\r\n" +
            "sec-ch-ua: \"Google Chrome\";v=\"159\", \"Not/A)Brand\";v=\"8\", \"Chromium\";v=\"159\"\r\n" +
            "sec-ch-ua-mobile: ?0\r\n" +
            "sec-ch-ua-platform: \"Linux\"\r\n" +
            "upgrade-insecure-requests: 1\r\n" +
            "user-agent: Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) " +
            "HeadlessChrome/159.0.0.0 Safari/537.36\r\n" +
            "accept: text/html,application/xhtml+xml,application/xml;q=0.9,image/jxl,image/avif,image/webp," +
            "image/apng,*/*;q=0.8,application/signed-exchange;v=b3;q=0.7\r\n" +
            "sec-fetch-site: none\r\n" +
            "sec-fetch-mode: navigate\r\n" +
            "sec-fetch-user: ?1\r\n" +
            "sec-fetch-dest: document\r\n" +
            "accept-encoding: gzip, deflate, br, zstd\r\n" +
            "accept-language: en-US,en;q=0.9\r\n" +
            "priority: u=0, i\r\n\r\n";

        private static HeaderField H(string name, string value) => new(name, value);

        private static (HPackEncoder, HPackDecoder) CreateCodec()
        {
            var memoryProvider = ArrayPoolMemoryProvider<char>.Default;
            var primitiveOperation = new PrimitiveOperation(new HuffmanCodec());

            return (new HPackEncoder(new EncodingContext(memoryProvider), primitiveOperation: primitiveOperation),
                new HPackDecoder(new DecodingContext(default, memoryProvider),
                    memoryProvider: memoryProvider, primitiveOperation: primitiveOperation));
        }

        [Theory]
        [InlineData(":authority", 1)]
        [InlineData(":method", 2)]
        [InlineData(":path", 4)]
        [InlineData(":scheme", 6)]
        [InlineData(":status", 8)]
        [InlineData("accept-encoding", 16)]
        [InlineData("Accept-Encoding", 16)]
        [InlineData("user-agent", 58)]
        [InlineData("www-authenticate", 61)]
        public void StaticName_IsFound_WhateverTheValueOfItsEntry(string name, int expectedIndex)
        {
            var context = new EncodingContext(ArrayPoolMemoryProvider<char>.Default);

            Assert.True(context.TryGetEntry(name.AsMemory(), out var index));
            Assert.Equal(expectedIndex, index);
        }

        [Fact]
        public void UnknownName_IsNotFound()
        {
            var context = new EncodingContext(ArrayPoolMemoryProvider<char>.Default);

            Assert.False(context.TryGetEntry("sec-fetch-site".AsMemory(), out _));
        }

        [Fact]
        public void DynamicName_GivesNewestEntry()
        {
            var table = new HPackEncodingDynamicTable(4096);

            table.Add(H("sec-fetch-site", "none"));
            table.Add(H("x-other", "1"));
            table.Add(H("Sec-Fetch-Site", "same-origin"));
            table.Add(H("x-last", "1"));

            Assert.True(table.TryGetName("sec-fetch-site".AsMemory(), out var index));
            Assert.Equal(63, index);
        }

        [Fact]
        public void DynamicName_SurvivesEvictionOfOlderEntry_ThenGoesWithTheLast()
        {
            var table = new HPackEncodingDynamicTable(68);

            table.Add(H("a", "1"));
            table.Add(H("a", "2"));
            table.Add(H("b", "1"));

            Assert.True(table.TryGetName("a".AsMemory(), out var index));
            Assert.Equal(63, index);
            Assert.False(table.TryGet(H("a", "1"), out _));
            Assert.True(table.TryGet(H("a", "2"), out _));

            table.Add(H("c", "1"));

            Assert.False(table.TryGetName("a".AsMemory(), out _));
            Assert.True(table.TryGetName("b".AsMemory(), out index));
            Assert.Equal(63, index);
        }

        [Fact]
        public void DynamicName_IsGone_WhenTableIsEmptied()
        {
            var table = new HPackEncodingDynamicTable(68);

            table.Add(H("a", "1"));
            Assert.Equal(-1, table.Add(H("z", new string('x', 100))));

            Assert.False(table.TryGetName("a".AsMemory(), out _));

            table.UpdateMaxSize(4096);
            table.Add(H("a", "1"));
            table.UpdateMaxSize(0);

            Assert.False(table.TryGetName("a".AsMemory(), out _));
        }

        [Fact]
        public void Path_And_AcceptEncoding_ReferToStaticName()
        {
            var (encoder, _) = CreateCodec();
            Span<byte> buffer = stackalloc byte[1024];

            var encoded = encoder.Encode(
                "GET /first HTTP/1.1\r\nHost: a.b\r\naccept-encoding: gzip, deflate, br, zstd\r\n\r\n".AsMemory(),
                buffer).ToArray();

            var path = Array.IndexOf(encoded, (byte) 0x04);

            Assert.Equal(0x85, encoded[path + 1]);
            Assert.Contains((byte) 0x50, encoded);
            Assert.Equal(1 + 5 + 1 + 7 + 1 + 19, encoded.Length);
        }

        [Fact]
        public void ChromeNavigation_HasTheSizeChromeGivesIt()
        {
            var (encoder, decoder) = CreateCodec();
            Span<byte> buffer = stackalloc byte[4096];
            Span<char> decodingBuffer = stackalloc char[4096];

            var encoded = encoder.Encode(ChromeNavigation.AsMemory(), buffer);

            Assert.Equal(459, encoded.Length);
            Assert.Equal(ChromeNavigation, decoder.Decode(encoded, decodingBuffer).ToString(), true);
        }

        [Fact]
        public void SecondRequest_TakesNamesFromDynamicTable_AndDecodes()
        {
            var (encoder, decoder) = CreateCodec();
            var buffer = new byte[4096];
            var decodingBuffer = new char[4096];

            const string first = "GET / HTTP/1.1\r\nHost: a.b\r\nsec-fetch-site: none\r\n\r\n";
            const string second = "GET / HTTP/1.1\r\nHost: a.b\r\nsec-fetch-site: same-origin\r\n\r\n";
            const string third = "GET / HTTP/1.1\r\nHost: a.b\r\nsec-fetch-site: none\r\n\r\n";

            var firstLength = encoder.Encode(first.AsMemory(), buffer).Length;
            Assert.Equal(first, decoder.Decode(buffer.AsSpan(0, firstLength), decodingBuffer).ToString(), true);

            var encoded = encoder.Encode(second.AsMemory(), buffer).ToArray();

            Assert.Equal(4 + 1 + 1 + 8, encoded.Length);
            Assert.Equal(0x40 | 62, encoded[4]);
            Assert.Equal(second, decoder.Decode(encoded, decodingBuffer).ToString(), true);

            encoded = encoder.Encode(third.AsMemory(), buffer).ToArray();

            Assert.Equal(5, encoded.Length);
            Assert.Equal(third, decoder.Decode(encoded, decodingBuffer).ToString(), true);

            Assert.True(encoder.Context.DynContent().Select(s => s.ToString().ToLowerInvariant())
                               .SequenceEqual(decoder.Context.DynContent().Select(s => s.ToString().ToLowerInvariant())));
        }

        [Fact]
        public void LongUnknownName_IsWrittenInLowerCase()
        {
            var (encoder, decoder) = CreateCodec();
            var buffer = new byte[8192];
            var decodingBuffer = new char[8192];
            var name = "X-" + new string('A', 1500);
            var input = $"GET / HTTP/1.1\r\nHost: a.b\r\n{name}: 1\r\n\r\n";

            var encoded = encoder.Encode(input.AsMemory(), buffer);
            var decoded = decoder.Decode(encoded, decodingBuffer).ToString();

            Assert.Contains($"\r\n{name.ToLowerInvariant()}: 1\r\n", decoded);
        }
    }
}
