// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using Fluxzy.Certificates;
using Fluxzy.Tests._Fixtures;
using System.Net.Http;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using Xunit;

namespace Fluxzy.Tests.Cli
{
    public class FluxzyAsWebServer
    {
        [Theory]
        [InlineData("127.0.0.1")]
        [InlineData("localhost")]
        public async Task Should_Retrieve_Ca_File(string host)
        {
            await using var proxyInstance  = await RequestHelper.WaitForSingleRequest();

            var requestMessage = new HttpRequestMessage(HttpMethod.Get,
                $"http://{host}:{proxyInstance.ListenPort}/ca");

            var httpClient = new HttpClient();

            var response = await httpClient.SendAsync(requestMessage);
            var responseString = await response.Content.ReadAsStringAsync();

            Assert.True(response.IsSuccessStatusCode);

            using var served = X509Certificate2.CreateFromPem(responseString);
            var expected = Certificate.UseDefault().GetX509Certificate();

            Assert.Equal(expected.Thumbprint, served.Thumbprint);
        }

        [Theory]
        [InlineData("127.0.0.1")]
        [InlineData("localhost")]
        public async Task Should_Retrieve_Main_Page(string host)
        {
            await using var proxyInstance  = await RequestHelper.WaitForSingleRequest();

            var requestMessage = new HttpRequestMessage(HttpMethod.Get,
                $"http://{host}:{proxyInstance.ListenPort}");

            var httpClient = new HttpClient();

            var response = await httpClient.SendAsync(requestMessage);
            var responseString = await response.Content.ReadAsStringAsync();

            Assert.True(response.IsSuccessStatusCode);
        }
    }
}
