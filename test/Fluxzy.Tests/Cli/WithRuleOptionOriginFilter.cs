// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Net.Http;
using System.Threading.Tasks;
using Fluxzy.Tests._Fixtures;
using Xunit;

namespace Fluxzy.Tests.Cli
{
    public class WithRuleOptionOriginFilter : WithRuleOptionBase
    {
        private static string Rule(params string[] origins)
        {
            return $"""
                    rules:
                    - filter:
                        typeKind: OriginFilter
                        origins:
                        - {string.Join("\n    - ", origins)}
                      action :
                        typeKind: addResponseHeaderAction
                        headerName: Passed
                        headerValue: true
                    """;
        }

        private async Task<bool> Passes(string yamlContent, string url)
        {
            using var response = await Exec(yamlContent, new HttpRequestMessage(HttpMethod.Get, url),
                allowAutoRedirect: false);

            await response.Content.ReadAsStringAsync();

            return response.Headers.TryGetValues("Passed", out _);
        }

        [Fact]
        public async Task Validate_OriginFilter_Https()
        {
            Assert.True(await Passes(Rule(TestConstants.Http11Host), TestConstants.TestDomain));
        }

        [Fact]
        public async Task Validate_OriginFilter_Among_Several()
        {
            Assert.True(await Passes(
                Rule("https://www.example.com", "http://localhost:5001", TestConstants.Http11Host),
                TestConstants.TestDomain));
        }

        [Fact]
        public async Task Validate_OriginFilter_Plain_Http_With_Port()
        {
            Assert.True(await Passes(Rule(TestConstants.PlainHttp11), $"{TestConstants.PlainHttp11}/ip"));
        }

        [Fact]
        public async Task Validate_OriginFilter_Not_Pass_On_Another_Scheme()
        {
            // The plain HTTP port of the host of an https origin
            Assert.False(await Passes(Rule(TestConstants.Http11Host), $"{TestConstants.PlainHttp11}/ip"));
        }

        [Fact]
        public async Task Validate_OriginFilter_Not_Pass_On_Another_Port()
        {
            // TestConstants.Http2Host is the same host on another port
            Assert.False(await Passes(Rule(TestConstants.Http2Host), TestConstants.TestDomain));
        }

        [Fact]
        public async Task Validate_OriginFilter_Not_Pass_On_Another_Host()
        {
            Assert.False(await Passes(Rule("https://www.example.com"), TestConstants.TestDomain));
        }
    }
}
