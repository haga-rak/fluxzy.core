// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Fluxzy.Rules.Actions;
using Xunit;

namespace Fluxzy.Tests.UnitTests.Dns
{
    public class DnsOverHttpsLoadTests
    {
        [Fact]
        public async Task Validate()
        {
            // Arrange
            var fluxzySetting = FluxzySetting.CreateLocalRandomPort();

            fluxzySetting.ConfigureRule()
                         .WhenAny()
                         .Do(new UseDnsOverHttpsAction("CLOUDFLARE"));

            fluxzySetting.UseBouncyCastleSslEngine();
            fluxzySetting.SkipRemoteCertificateValidation = true;

            await using var proxy = new Proxy(fluxzySetting);

            var endPoints = proxy.Run();

            var httpClient = HttpClientUtility.CreateHttpClient(endPoints, fluxzySetting);

            var count = 0;

            async Task<string?> DoRequest()
            {
                var requestMessage = new HttpRequestMessage(HttpMethod.Head, $"https://nothing-{count++}-{Guid.NewGuid().ToString()}.yahoo.fr/favicon.ico");

                // Act
                using var response = await httpClient.SendAsync(requestMessage);

                if (response.StatusCode < (HttpStatusCode)500)
                    return null;

                response.Headers.TryGetValues("x-fluxzy-network-error", out var networkError);

                return $"{(int)response.StatusCode} {string.Join(",", networkError ?? Array.Empty<string>())}";
            }

            var tasks = new List<Task<string?>>();

            for (int i = 0; i < 10; i++)
            {
                tasks.Add(DoRequest());
            }

            var results = await Task.WhenAll(tasks);

            Assert.All(results, Assert.Null);
        }
    }
}

