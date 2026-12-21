// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Fluxzy.Readers;
using Fluxzy.Rules.Filters;
using MessagePack;
using Xunit;

namespace Fluxzy.Tests.UnitTests.Archiving
{
    /// <summary>
    ///     The HTTP/2 fingerprint of the client is the last field of an archived exchange. An
    ///     archive written before the field existed has to stay readable, and so has a newer
    ///     one by a reader that does not know the field.
    /// </summary>
    public class ExchangeInfoClientH2FingerprintTests
    {
        private const string Chromium = "1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p";
        private const string Ja4 = "t13d1517h2_8daaf6152771_cb7bf5808d99";

        /// <summary>
        ///     The position of the field in the MessagePack array of an exchange.
        /// </summary>
        private const int ClientH2FingerprintKey = 21;

        private static ExchangeInfo ArchivedBeforeTheField()
        {
            using var reader = new FluxzyArchiveReader("_Files/Archives/pink-floyd.fxzy");

            return reader.ReadAllExchanges().First(e => e.StatusCode == 200);
        }

        internal static ExchangeInfo WithClientH2Fingerprint(ExchangeInfo exchange, string? fingerprint)
        {
            var json = JsonNode.Parse(
                JsonSerializer.Serialize(exchange, GlobalArchiveOption.DefaultSerializerOptions))!;

            json["clientH2Fingerprint"] = fingerprint;

            return json.Deserialize<ExchangeInfo>(GlobalArchiveOption.DefaultSerializerOptions)!;
        }

        private static object?[] ToArray(ExchangeInfo exchange)
        {
            var bytes = MessagePackSerializer.Serialize(exchange, GlobalArchiveOption.MessagePackSerializerOptions);

            return MessagePackSerializer.Deserialize<object?[]>(bytes);
        }

        private static ExchangeInfo FromArray(object?[] fields)
        {
            return MessagePackSerializer.Deserialize<ExchangeInfo>(
                MessagePackSerializer.Serialize(fields), GlobalArchiveOption.MessagePackSerializerOptions);
        }

        [Fact]
        public void An_Archive_Written_Before_The_Field_Has_No_Fingerprint()
        {
            using var reader = new FluxzyArchiveReader("_Files/Archives/pink-floyd.fxzy");

            var exchanges = reader.ReadAllExchanges().ToList();

            Assert.NotEmpty(exchanges);
            Assert.All(exchanges, e => Assert.Null(e.ClientH2Fingerprint));
        }

        [Fact]
        public void The_Fingerprint_Is_The_Last_Field_Of_The_Exchange()
        {
            var fields = ToArray(WithClientH2Fingerprint(ArchivedBeforeTheField(), Chromium));

            Assert.Equal(ClientH2FingerprintKey + 1, fields.Length);
            Assert.Equal(Chromium, fields[ClientH2FingerprintKey]);
        }

        [Fact]
        public void The_Fingerprint_Survives_The_Archive_Format_Next_To_The_Ja4()
        {
            var exchange = WithClientH2Fingerprint(
                ExchangeInfoClientJa4Tests.WithClientJa4(ArchivedBeforeTheField(), Ja4), Chromium);

            var read = MessagePackSerializer.Deserialize<ExchangeInfo>(
                MessagePackSerializer.Serialize(exchange, GlobalArchiveOption.MessagePackSerializerOptions),
                GlobalArchiveOption.MessagePackSerializerOptions);

            Assert.Equal(Chromium, read.ClientH2Fingerprint);
            Assert.Equal(Ja4, read.ClientJa4);
            Assert.Equal(exchange.FullUrl, read.FullUrl);
            Assert.Equal(exchange.StatusCode, read.StatusCode);
        }

        [Fact]
        public void An_Exchange_Without_Fingerprint_Stores_Nothing_In_Its_Place()
        {
            var fields = ToArray(ArchivedBeforeTheField());

            Assert.Null(fields[ClientH2FingerprintKey]);
        }

        /// <summary>
        ///     What a version that knows the JA4 and not this field wrote.
        /// </summary>
        [Fact]
        public void An_Exchange_That_Stops_At_The_Ja4_Is_Read_Without_Fingerprint()
        {
            var original = WithClientH2Fingerprint(
                ExchangeInfoClientJa4Tests.WithClientJa4(ArchivedBeforeTheField(), Ja4), Chromium);

            var read = FromArray(ToArray(original).Take(ClientH2FingerprintKey).ToArray());

            Assert.Null(read.ClientH2Fingerprint);
            Assert.Equal(Ja4, read.ClientJa4);
            Assert.Equal(original.FullUrl, read.FullUrl);
            Assert.Equal(original.ConnectionId, read.ConnectionId);
        }

        [Fact]
        public void Fields_After_The_Last_Known_One_Are_Skipped()
        {
            var original = WithClientH2Fingerprint(ArchivedBeforeTheField(), Chromium);
            var fields = ToArray(original).Concat(new object?[] { "later", 42, null }).ToArray();

            var read = FromArray(fields);

            Assert.Equal(Chromium, read.ClientH2Fingerprint);
            Assert.Equal(original.FullUrl, read.FullUrl);
        }

        [Fact]
        public void The_Fingerprint_Survives_Json()
        {
            var exchange = WithClientH2Fingerprint(ArchivedBeforeTheField(), Chromium);
            var json = JsonSerializer.Serialize(exchange, GlobalArchiveOption.DefaultSerializerOptions);

            Assert.Equal(Chromium, JsonNode.Parse(json)!["clientH2Fingerprint"]!.GetValue<string>());

            Assert.Equal(Chromium,
                JsonSerializer.Deserialize<ExchangeInfo>(json, GlobalArchiveOption.DefaultSerializerOptions)!
                              .ClientH2Fingerprint);
        }

        [Fact]
        public void Json_Without_The_Field_Is_Read_Without_Fingerprint()
        {
            var json = JsonNode.Parse(JsonSerializer.Serialize(
                ArchivedBeforeTheField(), GlobalArchiveOption.DefaultSerializerOptions))!.AsObject();

            json.Remove("clientH2Fingerprint");

            Assert.Null(json.Deserialize<ExchangeInfo>(GlobalArchiveOption.DefaultSerializerOptions)!
                            .ClientH2Fingerprint);
        }

        // ----- The filter on an archived exchange, which comes without its context -----

        [Theory]
        [InlineData(Chromium, StringSelectorOperation.Exact, true)]
        [InlineData("1:65536;2:0;4:6291456;6:262144|", StringSelectorOperation.StartsWith, true)]
        [InlineData("|m,a,s,p", StringSelectorOperation.EndsWith, true)]
        [InlineData("|15663105|", StringSelectorOperation.Contains, true)]
        [InlineData(@"^1:65536;.*\|m,a,s,p$", StringSelectorOperation.Regex, true)]
        [InlineData("1:65536;2:0;4:131072;5:16384|12517377|0|m,p,a,s", StringSelectorOperation.Exact, false)]
        [InlineData("|m,p,a,s", StringSelectorOperation.EndsWith, false)]
        public void The_Filter_Reads_The_Fingerprint_Of_An_Archived_Exchange(
            string pattern, StringSelectorOperation operation, bool expected)
        {
            var exchange = WithClientH2Fingerprint(ArchivedBeforeTheField(), Chromium);
            var filter = new H2ClientFingerprintFilter(pattern, operation);

            Assert.Equal(expected, filter.Apply(null, null!, exchange, null));
        }

        [Fact]
        public void The_Filter_Does_Not_Select_An_Archived_Exchange_Without_Fingerprint()
        {
            Assert.False(new H2ClientFingerprintFilter(".*", StringSelectorOperation.Regex)
                .Apply(null, null!, ArchivedBeforeTheField(), null));
        }
    }
}
