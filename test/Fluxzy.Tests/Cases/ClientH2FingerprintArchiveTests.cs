// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Fluxzy.Clients.H2;
using Fluxzy.Readers;
using Fluxzy.Rules;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Fluxzy.Tests._Fixtures;
using Xunit;

namespace Fluxzy.Tests.Cases
{
    /// <summary>
    ///     The filter on the HTTP/2 fingerprint of the client through a running proxy, and the
    ///     fingerprint stored with the archived exchange.
    /// </summary>
    public class ClientH2FingerprintArchiveTests
    {
        private const string Chromium = "1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p";
        private const string Firefox = "1:65536;2:0;4:131072;5:16384|12517377|0|m,p,a,s";
        private const string Header = "x-client-h2";

        private static readonly H2Fingerprint ChromiumFingerprint =
            H2Fingerprint.Parse(Chromium, new H2StreamPriority(256, 0, true));

        private static readonly H2Fingerprint FirefoxFingerprint =
            H2Fingerprint.Parse(Firefox, new H2StreamPriority(42), 3);

        /// <summary>
        ///     Gives the client the fingerprint the proxy read from its connection.
        /// </summary>
        private static Rule TellTheClient()
        {
            return new Rule(
                new AddResponseHeaderAction(Header, "${user.h2}"),
                new H2ClientFingerprintFilter("(?<h2>.+)", StringSelectorOperation.Regex));
        }

        private static string? HeaderOf(H2ShapedResponse response)
        {
            return response.Headers.Where(h => h.Key == Header).Select(h => h.Value).FirstOrDefault();
        }

        [Fact]
        public async Task The_Filter_Reads_The_Fingerprint_Of_The_Client_And_Makes_The_Proxy_Offer_H2()
        {
            await using var capture = await ClientH2FingerprintCapture.Start(false, false, TellTheClient());

            await using (var client = await H2ShapedClient.Connect(
                             capture.ProxyEndPoint, "localhost", capture.HostPort, FirefoxFingerprint)) {
                var first = await client.Get("/hello");
                var second = await client.Get("/hello");

                Assert.Equal(200, first.StatusCode);
                Assert.Equal(Firefox, HeaderOf(first));
                Assert.Equal(Firefox, HeaderOf(second));
            }

            var exchanges = await capture.Stop();

            Assert.Equal(2, exchanges.Count);
            Assert.All(exchanges, e => Assert.Equal(Firefox, e.ClientH2Fingerprint));

            // The filter selects the archived exchange as it selected the live one.
            Assert.All(exchanges, e => Assert.True(new H2ClientFingerprintFilter(Firefox).Apply(null, null!, e, null)));
            Assert.All(exchanges, e => Assert.False(new H2ClientFingerprintFilter(Chromium).Apply(null, null!, e, null)));
        }

        [Fact]
        public async Task The_Filter_Selects_The_Clients_With_The_Fingerprint_It_Names()
        {
            await using var capture = await ClientH2FingerprintCapture.Start(false, false, new Rule(
                new AddResponseHeaderAction(Header, "chromium"),
                new H2ClientFingerprintFilter("|m,a,s,p", StringSelectorOperation.EndsWith)));

            await using (var chromium = await H2ShapedClient.Connect(
                             capture.ProxyEndPoint, "localhost", capture.HostPort, ChromiumFingerprint)) {
                Assert.Equal("chromium", HeaderOf(await chromium.Get("/hello")));
            }

            await using (var firefox = await H2ShapedClient.Connect(
                             capture.ProxyEndPoint, "localhost", capture.HostPort, FirefoxFingerprint)) {
                Assert.Null(HeaderOf(await firefox.Get("/hello")));
            }

            var exchanges = await capture.Stop();

            Assert.Equal(new[] { Chromium, Firefox }, exchanges.Select(e => e.ClientH2Fingerprint));
        }

        [Fact]
        public async Task The_Archive_Holds_The_Fingerprint_When_It_Is_Mirrored()
        {
            await using var capture = await ClientH2FingerprintCapture.Start(
                false, false, new Rule(new MirrorClientFingerprintAction(), AnyFilter.Default));

            await using (var client = await H2ShapedClient.Connect(
                             capture.ProxyEndPoint, "localhost", capture.HostPort, ChromiumFingerprint)) {
                Assert.Equal(200, (await client.Get("/hello")).StatusCode);
            }

            Assert.Equal(Chromium, Assert.Single(await capture.Stop()).ClientH2Fingerprint);
        }

        /// <summary>
        ///     The setting that asks for the fingerprint of every client stores the HTTP/2 one
        ///     of the clients that speak HTTP/2 to the proxy.
        /// </summary>
        [Fact]
        public async Task The_Archive_Holds_The_Fingerprint_When_The_Setting_Asks_For_It_And_H2_Is_Served()
        {
            await using var capture = await ClientH2FingerprintCapture.Start(true, true);

            await using (var client = await H2ShapedClient.Connect(
                             capture.ProxyEndPoint, "localhost", capture.HostPort, FirefoxFingerprint)) {
                Assert.Equal(200, (await client.Get("/hello")).StatusCode);
            }

            var exchange = Assert.Single(await capture.Stop());

            Assert.Equal(Firefox, exchange.ClientH2Fingerprint);
            Assert.NotNull(exchange.ClientJa4);
        }

        /// <summary>
        ///     That setting alone does not make the proxy offer HTTP/2: only a rule that reads
        ///     the fingerprint does.
        /// </summary>
        [Fact]
        public async Task The_Setting_Alone_Does_Not_Make_The_Proxy_Offer_H2()
        {
            await using var capture = await ClientH2FingerprintCapture.Start(false, true);

            await Assert.ThrowsAsync<H2NotNegotiatedException>(() => H2ShapedClient.Connect(
                capture.ProxyEndPoint, "localhost", capture.HostPort, ChromiumFingerprint));

            using (var client = Socks5ClientFactory.Create(capture.ProxyEndPoint, httpVersion: HttpVersion.Version11)) {
                using var response = await client.GetAsync($"https://localhost:{capture.HostPort}/hello");

                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }

            var exchange = Assert.Single(await capture.Stop());

            Assert.Null(exchange.ClientH2Fingerprint);
            Assert.NotNull(exchange.ClientJa4);
        }

        [Fact]
        public async Task The_Archive_Holds_No_Fingerprint_By_Default()
        {
            await using var capture = await ClientH2FingerprintCapture.Start(true, false);

            await using (var client = await H2ShapedClient.Connect(
                             capture.ProxyEndPoint, "localhost", capture.HostPort, ChromiumFingerprint)) {
                Assert.Equal(200, (await client.Get("/hello")).StatusCode);
            }

            Assert.Null(Assert.Single(await capture.Stop()).ClientH2Fingerprint);
        }

        [Fact]
        public async Task An_Exchange_Sent_Over_Http11_Has_No_Fingerprint_In_The_Archive()
        {
            await using var capture = await ClientH2FingerprintCapture.Start(false, false, TellTheClient());

            using (var client = Socks5ClientFactory.Create(capture.ProxyEndPoint, httpVersion: HttpVersion.Version11)) {
                using var response = await client.GetAsync($"https://localhost:{capture.HostPort}/hello");

                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.False(response.Headers.Contains(Header));
            }

            Assert.Null(Assert.Single(await capture.Stop()).ClientH2Fingerprint);
        }
    }
}
