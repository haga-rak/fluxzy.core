// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using Fluxzy.Clients.Dns;
using Xunit;

namespace Fluxzy.Tests.UnitTests.Dns
{
    public class DnsOverHttpsResolverTests
    {
        [Theory]
        [InlineData("CLOUDFLARE", "one.one.one.one", "1.1.1.1")]
        [InlineData("GOOGLE", "one.one.one.one", "1.1.1.1")]
        public async Task Test(string nameOfUri, string hostname, string ipAddress)
        {
            // Arrange
            var resolver = new DnsOverHttpsResolver(nameOfUri, null);
            var ip = IPAddress.Parse(ipAddress);

            // Act
            var result = await resolver.SolveDnsAll(hostname);

            // Assert
            Assert.Contains(ip, result);
        }

        [Theory]
        [InlineData("\"Response from 1.2.3.4.\"", "Response from 1.2.3.4.")]
        [InlineData("[\"EDE(22): No Reachable Authority\"]", "EDE(22): No Reachable Authority")]
        [InlineData("[\"first\",\"second\"]", "first; second")]
        [InlineData("[]", "")]
        [InlineData("null", null)]
        public void Read_Response_With_Comment(string jsonComment, string? expected)
        {
            var json = "{\"Status\":0,\"Answer\":[{\"name\":\"a.com\",\"type\":1,\"TTL\":60,\"data\":\"1.2.3.4\"}]," +
                       $"\"Comment\":{jsonComment}}}";

            var response = JsonSerializer.Deserialize<DnsOverHttpsResponse>(json)!;

            Assert.Equal(expected, response.Comment);
            Assert.Equal("1.2.3.4", response.Answers.Single().Data);
        }
    }
}
