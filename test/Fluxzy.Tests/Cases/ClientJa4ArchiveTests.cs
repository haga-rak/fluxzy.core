// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Fluxzy.Clients.Mock;
using Fluxzy.Core.ClientHello;
using Fluxzy.Rules;
using Fluxzy.Rules.Actions.HighLevelActions;
using Fluxzy.Rules.Filters;
using Fluxzy.Rules.Filters.RequestFilters;
using Fluxzy.Tests._Fixtures;
using Xunit;

namespace Fluxzy.Tests.Cases
{
    /// <summary>
    ///     A proxy that archives to a directory, read back once the proxy is stopped.
    /// </summary>
    public class ClientJa4ArchiveTests
    {
        private static void CollectForEveryClient(FluxzySetting setting)
        {
            setting.SetCollectTlsClientFingerprint(true);
        }

        [Theory]
        [InlineData("chrome")]
        [InlineData("firefox")]
        [InlineData("curl-tls12-http11")]
        public async Task The_Archive_Holds_The_Ja4_Of_The_Client_When_The_Setting_Asks_For_It(string name)
        {
            using var capture = await ClientJa4Capture.Create(name, CollectForEveryClient);

            var exchange = Assert.Single(capture.ReadExchanges());

            Assert.Equal(200, exchange.StatusCode);
            Assert.Equal(ClientJa4Capture.Fingerprint(name).Ja4, exchange.ClientJa4);
        }

        [Fact]
        public async Task The_Archive_Holds_The_Ja4_Of_The_Client_When_A_Rule_Reads_It()
        {
            using var capture = await ClientJa4Capture.Create("chrome", ClientJa4Capture.ReadByARule);

            var exchange = Assert.Single(capture.ReadExchanges());
            var ja4 = ClientJa4Capture.Fingerprint("chrome").Ja4;

            Assert.Equal(ja4, exchange.ClientJa4);

            // The filters select the archived exchange as they selected the live one.
            Assert.True(new TlsClientFingerprintFilter(ja4).Apply(null, null!, exchange, null));
            Assert.True(new TlsClientNameFilter("Chrome").Apply(null, null!, exchange, null));
        }

        [Fact]
        public async Task The_Archive_Holds_No_Ja4_By_Default()
        {
            using var capture = await ClientJa4Capture.Create("chrome", _ => { });

            var exchange = Assert.Single(capture.ReadExchanges());

            Assert.Equal(200, exchange.StatusCode);
            Assert.Null(exchange.ClientJa4);
        }

        [Fact]
        public void The_Setting_Is_Off_By_Default_And_Is_Kept_By_Serialization()
        {
            var setting = FluxzySetting.CreateLocalRandomPort();

            Assert.False(setting.CollectTlsClientFingerprint);

            setting.SetCollectTlsClientFingerprint(true);

            var json = JsonSerializer.Serialize(setting, GlobalArchiveOption.ConfigSerializerOptions);
            var restored = JsonSerializer.Deserialize<FluxzySetting>(json, GlobalArchiveOption.ConfigSerializerOptions)!;

            Assert.True(restored.CollectTlsClientFingerprint);
        }

        [Fact]
        public async Task The_Setting_Can_Be_Turned_Off_Again()
        {
            using var capture = await ClientJa4Capture.Create("chrome", setting => {
                setting.SetCollectTlsClientFingerprint(true);
                setting.SetCollectTlsClientFingerprint(false);
            });

            Assert.Null(Assert.Single(capture.ReadExchanges()).ClientJa4);
        }

        [Fact]
        public async Task Every_Exchange_Of_A_Client_Has_Its_Ja4()
        {
            using var capture = await ClientJa4Capture.Create(CollectForEveryClient, async setup => {
                await setup.Get("/first");
                await setup.Get("/second");
                await setup.Get("/third");
            });

            var exchanges = capture.ReadExchanges();

            Assert.Equal(3, exchanges.Count);
            Assert.All(exchanges, e => Assert.True(Ja4Syntax.IsValid(e.ClientJa4 ?? string.Empty), e.ClientJa4));
            Assert.Single(exchanges.Select(e => e.ClientJa4).Distinct());
        }

        [Fact]
        public async Task An_Exchange_That_Did_Not_Come_Through_Tls_Has_No_Ja4()
        {
            using var capture = await ClientJa4Capture.Create(
                setting => {
                    CollectForEveryClient(setting);

                    setting.AddAlterationRules(new Rule(
                        new MockedResponseAction(new MockedResponseContent(200, BodyContent.CreateFromString("plain"))),
                        new HostFilter("plain.fluxzy.test")));
                },
                async setup => {
                    using var response = await setup.Client.GetAsync("http://plain.fluxzy.test/");

                    Assert.Equal(200, (int) response.StatusCode);
                });

            var exchange = Assert.Single(capture.ReadExchanges());

            Assert.Null(exchange.ClientJa4);
        }
    }
}
