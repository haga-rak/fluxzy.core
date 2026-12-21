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
    ///     The JA4 of the client is a field added at the end of an archived exchange. An archive
    ///     written before the field existed has to stay readable, and so has a newer one by a
    ///     reader that does not know the field.
    /// </summary>
    public class ExchangeInfoClientJa4Tests
    {
        private const string Chrome = "t13d1517h2_8daaf6152771_cb7bf5808d99";

        /// <summary>
        ///     The position of the field in the MessagePack array of an exchange.
        /// </summary>
        private const int ClientJa4Key = 20;

        /// <summary>
        ///     An exchange of an archive that was written before the field existed.
        /// </summary>
        private static ExchangeInfo ArchivedBeforeTheField()
        {
            using var reader = new FluxzyArchiveReader("_Files/Archives/pink-floyd.fxzy");

            return reader.ReadAllExchanges().First(e => e.StatusCode == 200);
        }

        internal static ExchangeInfo WithClientJa4(ExchangeInfo exchange, string? ja4)
        {
            var json = JsonNode.Parse(
                JsonSerializer.Serialize(exchange, GlobalArchiveOption.DefaultSerializerOptions))!;

            json["clientJa4"] = ja4;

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
        public void An_Archive_Written_Before_The_Field_Has_No_Ja4()
        {
            using var reader = new FluxzyArchiveReader("_Files/Archives/pink-floyd.fxzy");

            var exchanges = reader.ReadAllExchanges().ToList();

            Assert.NotEmpty(exchanges);
            Assert.All(exchanges, e => Assert.Null(e.ClientJa4));
        }

        [Fact]
        public void The_Ja4_Has_Its_Own_Position_After_The_Older_Fields()
        {
            var fields = ToArray(WithClientJa4(ArchivedBeforeTheField(), Chrome));

            Assert.True(fields.Length > ClientJa4Key);
            Assert.Equal(Chrome, fields[ClientJa4Key]);
        }

        [Fact]
        public void The_Ja4_Survives_The_Archive_Format()
        {
            var exchange = WithClientJa4(ArchivedBeforeTheField(), Chrome);

            var read = MessagePackSerializer.Deserialize<ExchangeInfo>(
                MessagePackSerializer.Serialize(exchange, GlobalArchiveOption.MessagePackSerializerOptions),
                GlobalArchiveOption.MessagePackSerializerOptions);

            Assert.Equal(Chrome, read.ClientJa4);
            Assert.Equal(exchange.FullUrl, read.FullUrl);
            Assert.Equal(exchange.StatusCode, read.StatusCode);
        }

        [Fact]
        public void An_Exchange_Without_Ja4_Stores_Nothing_In_Its_Place()
        {
            var fields = ToArray(ArchivedBeforeTheField());

            Assert.Null(fields[ClientJa4Key]);
        }

        [Fact]
        public void An_Exchange_That_Stops_Before_The_Field_Is_Read_Without_Ja4()
        {
            var original = WithClientJa4(ArchivedBeforeTheField(), Chrome);
            var fields = ToArray(original).Take(ClientJa4Key).ToArray();

            var read = FromArray(fields);

            Assert.Null(read.ClientJa4);
            Assert.Equal(original.FullUrl, read.FullUrl);
            Assert.Equal(original.StatusCode, read.StatusCode);
            Assert.Equal(original.ConnectionId, read.ConnectionId);
        }

        /// <summary>
        ///     What a reader that does not know the field relies on: fields after the last one
        ///     it knows are skipped.
        /// </summary>
        [Fact]
        public void Fields_After_The_Last_Known_One_Are_Skipped()
        {
            var original = WithClientJa4(ArchivedBeforeTheField(), Chrome);
            var fields = ToArray(original).Concat(new object?[] { "later", 42, null }).ToArray();

            var read = FromArray(fields);

            Assert.Equal(Chrome, read.ClientJa4);
            Assert.Equal(original.FullUrl, read.FullUrl);
        }

        [Fact]
        public void The_Ja4_Survives_Json()
        {
            var exchange = WithClientJa4(ArchivedBeforeTheField(), Chrome);
            var json = JsonSerializer.Serialize(exchange, GlobalArchiveOption.DefaultSerializerOptions);

            Assert.Equal(Chrome, JsonNode.Parse(json)!["clientJa4"]!.GetValue<string>());
            Assert.Equal(Chrome,
                JsonSerializer.Deserialize<ExchangeInfo>(json, GlobalArchiveOption.DefaultSerializerOptions)!
                              .ClientJa4);
        }

        [Fact]
        public void Json_Without_The_Field_Is_Read_Without_Ja4()
        {
            var json = JsonNode.Parse(JsonSerializer.Serialize(
                ArchivedBeforeTheField(), GlobalArchiveOption.DefaultSerializerOptions))!.AsObject();

            json.Remove("clientJa4");

            Assert.Null(json.Deserialize<ExchangeInfo>(GlobalArchiveOption.DefaultSerializerOptions)!.ClientJa4);
        }

        // ----- The filters on an archived exchange, which comes without its context -----

        [Theory]
        [InlineData(Chrome, StringSelectorOperation.Exact, true)]
        [InlineData("t13d1517h2_", StringSelectorOperation.StartsWith, true)]
        [InlineData("_cb7bf5808d99", StringSelectorOperation.EndsWith, true)]
        [InlineData("t13d1516h2_8daaf6152771_02713d6af862", StringSelectorOperation.Exact, false)]
        public void The_Fingerprint_Filter_Reads_The_Ja4_Of_An_Archived_Exchange(
            string pattern, StringSelectorOperation operation, bool expected)
        {
            var exchange = WithClientJa4(ArchivedBeforeTheField(), Chrome);
            var filter = new TlsClientFingerprintFilter(pattern, operation);

            Assert.Equal(expected, filter.Apply(null, null!, exchange, null));
        }

        [Theory]
        [InlineData("Chrome", StringSelectorOperation.Exact, true)]
        [InlineData("Chrome Linux 158", StringSelectorOperation.Exact, true)]
        [InlineData("chrome", StringSelectorOperation.Exact, true)]
        [InlineData("Linux", StringSelectorOperation.Contains, true)]
        [InlineData("Firefox", StringSelectorOperation.Exact, false)]
        public void The_Name_Filter_Names_The_Client_Of_An_Archived_Exchange_With_The_BuiltIn_Database(
            string pattern, StringSelectorOperation operation, bool expected)
        {
            var exchange = WithClientJa4(ArchivedBeforeTheField(), Chrome);
            var filter = new TlsClientNameFilter(pattern, operation);

            Assert.Equal(expected, filter.Apply(null, null!, exchange, null));
        }

        [Fact]
        public void Neither_Filter_Selects_An_Archived_Exchange_Without_Ja4()
        {
            var exchange = ArchivedBeforeTheField();

            Assert.False(new TlsClientFingerprintFilter(".*", StringSelectorOperation.Regex)
                .Apply(null, null!, exchange, null));

            Assert.False(new TlsClientNameFilter(".*", StringSelectorOperation.Regex)
                .Apply(null, null!, exchange, null));
        }

        [Fact]
        public void The_Name_Filter_Does_Not_Know_A_Ja4_That_Is_Not_In_The_Database()
        {
            var exchange = WithClientJa4(ArchivedBeforeTheField(), "t13d0000h2_000000000000_000000000000");

            Assert.False(new TlsClientNameFilter(".*", StringSelectorOperation.Regex)
                .Apply(null, null!, exchange, null));

            Assert.True(new TlsClientFingerprintFilter("t13d0000h2_", StringSelectorOperation.StartsWith)
                .Apply(null, null!, exchange, null));
        }
    }
}
