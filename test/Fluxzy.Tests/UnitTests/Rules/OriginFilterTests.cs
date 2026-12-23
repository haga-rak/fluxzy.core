// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Collections.Generic;
using System.Linq;
using Fluxzy.Core;
using Fluxzy.Rules;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Fluxzy.Rules.Filters.RequestFilters;
using Xunit;

namespace Fluxzy.Tests.UnitTests.Rules
{
    public class OriginFilterTests
    {
        private static bool Selects(OriginFilter filter, string host, int port, bool secure)
        {
            return filter.Apply(null, new Authority(host, port, secure), null, null);
        }

        [Theory]
        [InlineData("https://api.example.com", "api.example.com", 443, true)]
        [InlineData("https://api.example.com/", "api.example.com", 443, true)]
        [InlineData("https://api.example.com:443", "api.example.com", 443, true)]
        [InlineData("HTTPS://API.Example.com", "api.example.com", 443, true)]
        [InlineData("https://api.example.com", "API.EXAMPLE.COM", 443, true)]
        [InlineData("https://api.example.com:8443", "api.example.com", 8443, true)]
        [InlineData("http://localhost:5001", "localhost", 5001, false)]
        [InlineData("http://api.example.com", "api.example.com", 80, false)]
        [InlineData("wss://api.example.com", "api.example.com", 443, true)]
        [InlineData("ws://localhost:5001", "localhost", 5001, false)]
        [InlineData("http://127.0.0.1:5001", "127.0.0.1", 5001, false)]
        [InlineData("https://[::1]:8443", "::1", 8443, true)]
        [InlineData("https://[::1]:8443", "[::1]", 8443, true)]
        [InlineData("https://[2001:db8::1]", "2001:db8::1", 443, true)]
        [InlineData("  https://api.example.com  ", "api.example.com", 443, true)]
        public void An_Exchange_To_The_Origin_Is_Selected(string origin, string host, int port, bool secure)
        {
            Assert.True(Selects(new OriginFilter(origin), host, port, secure));
        }

        [Theory]
        // Plain HTTP to the host of an https origin
        [InlineData("https://api.example.com", "api.example.com", 443, false)]
        [InlineData("https://api.example.com", "api.example.com", 80, false)]
        [InlineData("http://api.example.com", "api.example.com", 80, true)]
        // Another port
        [InlineData("https://api.example.com", "api.example.com", 8443, true)]
        [InlineData("http://localhost:5001", "localhost", 5002, false)]
        // The host is compared as a whole
        [InlineData("https://api.example.com", "api.example.com.evil.test", 443, true)]
        [InlineData("https://api.example.com", "evil-api.example.com", 443, true)]
        [InlineData("https://example.com", "api.example.com", 443, true)]
        [InlineData("http://localhost:5001", "127.0.0.1", 5001, false)]
        public void An_Exchange_To_Another_Origin_Is_Not_Selected(string origin, string host, int port, bool secure)
        {
            Assert.False(Selects(new OriginFilter(origin), host, port, secure));
        }

        [Theory]
        [InlineData("api.example.com")]
        [InlineData("api.example.com:443")]
        [InlineData("//api.example.com")]
        [InlineData("ftp://api.example.com")]
        [InlineData("https://")]
        [InlineData("https://api.example.com/v1")]
        [InlineData("https://api.example.com?a=b")]
        [InlineData("https://user@api.example.com")]
        [InlineData("https://api.example.com:")]
        [InlineData("https://api.example.com:port")]
        [InlineData("https://api.example.com:0")]
        [InlineData("https://api.example.com:70000")]
        [InlineData("https://[::1")]
        [InlineData("https://[::1]8443")]
        [InlineData("")]
        [InlineData("   ")]
        public void What_Is_Not_An_Origin_Selects_Nothing_And_Is_Reported(string origin)
        {
            Assert.False(OriginFilter.TryParse(origin, out _));
            Assert.False(Selects(new OriginFilter(origin), "api.example.com", 443, true));

            var warning = Assert.Single(Warnings(new OriginFilter(origin)));

            Assert.Contains($"`{origin}` is not an origin", warning);
        }

        [Fact]
        public void One_Of_Several_Origins_Is_Enough()
        {
            var filter = new OriginFilter("https://api.example.com", "https://billing.example.com",
                "http://localhost:5001");

            Assert.True(Selects(filter, "api.example.com", 443, true));
            Assert.True(Selects(filter, "billing.example.com", 443, true));
            Assert.True(Selects(filter, "localhost", 5001, false));
            Assert.False(Selects(filter, "www.example.com", 443, true));
            Assert.False(Selects(filter, "localhost", 5001, true));
        }

        [Fact]
        public void An_Origin_That_Is_Not_Valid_Does_Not_Disable_The_Others()
        {
            var filter = new OriginFilter("api.example.com", "https://billing.example.com");

            Assert.True(Selects(filter, "billing.example.com", 443, true));
            Assert.False(Selects(filter, "api.example.com", 443, true));
        }

        [Fact]
        public void Inverted_Selects_Every_Other_Origin()
        {
            var filter = new OriginFilter("https://api.example.com") { Inverted = true };

            Assert.False(Selects(filter, "api.example.com", 443, true));
            Assert.True(Selects(filter, "www.example.com", 443, true));
            Assert.True(Selects(filter, "api.example.com", 80, false));
        }

        [Fact]
        public void A_List_That_Changes_Is_Read_Again()
        {
            var filter = new OriginFilter("https://api.example.com");

            Assert.False(Selects(filter, "billing.example.com", 443, true));

            filter.Origins.Add("https://billing.example.com");

            Assert.True(Selects(filter, "billing.example.com", 443, true));

            filter.Origins[0] = "https://www.example.com";

            Assert.False(Selects(filter, "api.example.com", 443, true));
            Assert.True(Selects(filter, "www.example.com", 443, true));

            filter.Origins = new List<string> { "http://localhost:5001" };

            Assert.False(Selects(filter, "www.example.com", 443, true));
            Assert.True(Selects(filter, "localhost", 5001, false));
        }

        [Fact]
        public void A_Filter_Without_Origin_Selects_Nothing_And_Is_Reported()
        {
            var filter = new OriginFilter();

            Assert.False(Selects(filter, "api.example.com", 443, true));
            Assert.Contains("lists no origin", Assert.Single(Warnings(filter)));
        }

        [Fact]
        public void Valid_Origins_And_Variables_Are_Not_Reported()
        {
            Assert.Empty(Warnings(new OriginFilter("https://api.example.com", "http://localhost:5001",
                "https://${env.API_HOST}", "${env.API_ORIGIN}")));
        }

        [Fact]
        public void An_Origin_Nested_In_A_Collection_Is_Reported()
        {
            var collection = new FilterCollection(AnyFilter.Default, new OriginFilter("api.example.com"));

            Assert.Contains("`api.example.com` is not an origin", Assert.Single(Warnings(collection)));
        }

        [Fact]
        public void Survives_A_Yaml_Round_Trip()
        {
            var parser = new RuleConfigParser();

            var yaml = parser.GetYamlFromRule(new Rule(new ApplyCommentAction("selected"),
                new OriginFilter("https://api.example.com", "http://localhost:5001")));

            var ruleSet = parser.TryGetRuleSetFromYaml("rules:\n" + string.Join("\n",
                yaml.Split('\n').Select((line, index) => (index == 0 ? "- " : "  ") + line)), out var errors);

            Assert.True(errors == null || errors.Count == 0, errors?.FirstOrDefault()?.Message);

            var filter = Assert.IsType<OriginFilter>(ruleSet!.Rules.Single().GetAllRules().Single().Filter);

            Assert.Equal(new[] { "https://api.example.com", "http://localhost:5001" }, filter.Origins);
        }

        private static List<string> Warnings(Filter filter)
        {
            var setting = FluxzySetting.CreateDefault();

            setting.AddAlterationRules(new ApplyCommentAction("selected"), filter);

            return AggregateFluxzySettingAnalyzer.Instance.Validate(setting)
                                                 .Where(r => r.Level == ValidationRuleLevel.Warning)
                                                 .Where(r => r.SenderName == "OriginFilterValidator")
                                                 .Select(r => r.Message)
                                                 .ToList();
        }
    }
}
