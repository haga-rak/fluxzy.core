// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Threading.Tasks;
using Fluxzy.Clients.H2;
using Fluxzy.Rules;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Fluxzy.Tests._Fixtures;
using Fluxzy.Tests.UnitTests.ClientH2Fingerprint;
using Xunit;

namespace Fluxzy.Tests.Cases
{
    /// <summary>
    ///     The HTTP/2 fingerprint of a client can only be read when the client speaks HTTP/2 to
    ///     fluxzy. While a rule reads it, HTTP/2 is offered to clients without the ServeH2 option.
    ///     None of the proxies here has that option.
    /// </summary>
    public class ClientH2FingerprintServeH2Tests
    {
        private static readonly H2Fingerprint Chromium = H2Fingerprint.Parse(
            "1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p", new H2StreamPriority(256, 0, true));

        [Fact]
        public async Task A_Rule_That_Reads_The_Fingerprint_Makes_The_Proxy_Offer_H2()
        {
            var probe = new ClientH2FingerprintProbeAction();

            await using var host = await InProcessHost.Create(suppressLogging: true);
            await using var proxy = StartProxy(out var endPoint, new Rule(probe, AnyFilter.Default));
            await using var client = await H2ShapedClient.Connect(endPoint, "localhost", host.Port, Chromium);

            var response = await client.Get("/hello");

            Assert.Equal(200, response.StatusCode);
            Assert.Equal(Chromium, Assert.Single(probe.Seen));
        }

        [Fact]
        public async Task A_Filter_That_Reads_The_Fingerprint_Does_The_Same()
        {
            await using var host = await InProcessHost.Create(suppressLogging: true);

            await using var proxy = StartProxy(out var endPoint, new Rule(
                new AddResponseHeaderAction("x-h2-fingerprint-known", "yes"), new ClientH2FingerprintProbeFilter()));

            await using var client = await H2ShapedClient.Connect(endPoint, "localhost", host.Port, Chromium);

            var response = await client.Get("/hello");

            Assert.Contains(response.Headers, h => h.Key == "x-h2-fingerprint-known");
        }

        [Fact]
        public async Task Without_Such_A_Rule_H2_Is_Not_Offered()
        {
            await using var host = await InProcessHost.Create(suppressLogging: true);

            await using var proxy = StartProxy(out var endPoint,
                new Rule(new ClientH2FingerprintUndeclaredReaderAction(), AnyFilter.Default));

            var exception = await Assert.ThrowsAsync<H2NotNegotiatedException>(
                () => H2ShapedClient.Connect(endPoint, "localhost", host.Port, Chromium));

            Assert.Equal(SslApplicationProtocol.Http11, exception.Negotiated);
        }

        /// <summary>
        ///     ServeHttp11Action keeps a host on HTTP/1.1, as it does with the ServeH2 option.
        /// </summary>
        [Fact]
        public async Task A_Host_Forced_To_Http11_Stays_On_Http11()
        {
            var probe = new ClientH2FingerprintProbeAction();

            await using var host = await InProcessHost.Create(suppressLogging: true);

            await using var proxy = StartProxy(out var endPoint,
                new Rule(probe, AnyFilter.Default),
                new Rule(new ServeHttp11Action(), AnyFilter.Default));

            var exception = await Assert.ThrowsAsync<H2NotNegotiatedException>(
                () => H2ShapedClient.Connect(endPoint, "localhost", host.Port, Chromium));

            Assert.Equal(SslApplicationProtocol.Http11, exception.Negotiated);
        }

        /// <summary>
        ///     A client that does not offer HTTP/2 is served as before, without a fingerprint.
        /// </summary>
        [Fact]
        public async Task A_Client_That_Only_Speaks_Http11_Is_Served_Over_Http11()
        {
            var probe = new ClientH2FingerprintProbeAction();

            await using var host = await InProcessHost.Create(suppressLogging: true);
            await using var proxy = StartProxy(out var endPoint, new Rule(probe, AnyFilter.Default));

            using var client = Socks5ClientFactory.Create(endPoint, httpVersion: HttpVersion.Version11);
            using var response = await client.GetAsync($"{host.BaseUrl}/hello");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(HttpVersion.Version11, response.Version);
            Assert.Null(Assert.Single(probe.Seen));
        }

        [Fact]
        public async Task A_Socks5_Client_Is_Offered_H2_As_Well()
        {
            var probe = new ClientH2FingerprintProbeAction();

            await using var host = await InProcessHost.Create(suppressLogging: true);
            await using var proxy = StartProxy(out var endPoint, new Rule(probe, AnyFilter.Default));

            using var client = Socks5ClientFactory.Create(endPoint, httpVersion: HttpVersion.Version20);
            using var response = await client.GetAsync($"{host.BaseUrl}/hello");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(HttpVersion.Version20, response.Version);
            Assert.NotNull(Assert.Single(probe.Seen));
        }

        [Fact]
        public async Task A_Reverse_Proxy_Offers_H2_As_Well()
        {
            var probe = new ClientH2FingerprintProbeAction();

            await using var host = await InProcessHost.Create(suppressLogging: true);

            var setting = FluxzySetting.CreateLocalRandomPort();

            setting.SetReverseMode(true);
            setting.SetReverseModeForcedPort(host.Port);
            setting.AddAlterationRules(new SkipRemoteCertificateValidationAction(), AnyFilter.Default);
            setting.AddAlterationRules(new Rule(probe, AnyFilter.Default));

            await using var proxy = new Proxy(setting);

            var endPoint = proxy.Run().First();

            await using var client = await H2ShapedClient.ConnectDirect(
                new IPEndPoint(IPAddress.Loopback, endPoint.Port), "localhost", Chromium);

            Assert.Equal(200, (await client.Get("/hello")).StatusCode);
            Assert.Equal(Chromium, Assert.Single(probe.Seen));
        }

        /// <summary>
        ///     The rules of a running proxy can be replaced: what is offered to the next client
        ///     follows them.
        /// </summary>
        [Fact]
        public async Task Rules_Updated_At_Runtime_Are_Followed()
        {
            var probe = new ClientH2FingerprintProbeAction();
            var skipValidation = new Rule(new SkipRemoteCertificateValidationAction(), AnyFilter.Default);

            await using var host = await InProcessHost.Create(suppressLogging: true);
            await using var proxy = StartProxy(out var endPoint);

            await Assert.ThrowsAsync<H2NotNegotiatedException>(
                () => H2ShapedClient.Connect(endPoint, "localhost", host.Port, Chromium));

            proxy.UpdateRules(new[] { skipValidation, new Rule(probe, AnyFilter.Default) });

            await using (var client = await H2ShapedClient.Connect(endPoint, "localhost", host.Port, Chromium)) {
                Assert.Equal(200, (await client.Get("/hello")).StatusCode);
            }

            Assert.Equal(Chromium, Assert.Single(probe.Seen));

            proxy.UpdateRules(new[] { skipValidation });

            await Assert.ThrowsAsync<H2NotNegotiatedException>(
                () => H2ShapedClient.Connect(endPoint, "localhost", host.Port, Chromium));
        }

        private static Proxy StartProxy(out IPEndPoint endPoint, params Rule[] rules)
        {
            var setting = FluxzySetting.CreateLocalRandomPort();

            setting.AddAlterationRules(new SkipRemoteCertificateValidationAction(), AnyFilter.Default);
            setting.AddAlterationRules(rules);

            var proxy = new Proxy(setting);

            endPoint = proxy.Run().First();

            return proxy;
        }
    }
}
