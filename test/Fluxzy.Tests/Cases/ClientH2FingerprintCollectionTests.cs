// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Fluxzy.Clients.H2;
using Fluxzy.Core.ClientHello;
using Fluxzy.Rules;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Fluxzy.Tests._Fixtures;
using Fluxzy.Tests.UnitTests.ClientH2Fingerprint;
using Fluxzy.Tests.UnitTests.ClientHello;
using Xunit;

namespace Fluxzy.Tests.Cases
{
    /// <summary>
    ///     Collection of the HTTP/2 fingerprint of a client through a running proxy that serves
    ///     HTTP/2. The client sends a chosen first flight, and the fingerprint the rules find
    ///     is compared with it.
    /// </summary>
    public class ClientH2FingerprintCollectionTests
    {
        private const string Chromium = "1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p";
        private const string Firefox = "1:65536;2:0;4:131072;5:16384|12517377|0|m,p,a,s";

        public static IEnumerable<object?[]> Fingerprints()
        {
            return H2ShapedClientTests.Fingerprints();
        }

        private static H2Fingerprint Create(string text, int? weight, bool exclusive, int firstStream)
        {
            return H2Fingerprint.Parse(
                text, weight.HasValue ? new H2StreamPriority(weight.Value, 0, exclusive) : null, firstStream);
        }

        private static readonly H2Fingerprint ChromiumFingerprint = Create(Chromium, 256, true, 1);

        [Theory]
        [MemberData(nameof(Fingerprints))]
        public async Task A_Rule_That_Reads_It_Gets_The_Fingerprint_The_Client_Sent(
            string text, int? weight, bool exclusive, int firstStream)
        {
            var fingerprint = Create(text, weight, exclusive, firstStream);
            var probe = new ClientH2FingerprintProbeAction();

            await using var host = await InProcessHost.Create(suppressLogging: true);
            await using var proxy = StartProxy(out var endPoint, new Rule(probe, AnyFilter.Default));
            await using var client = await H2ShapedClient.Connect(endPoint, "localhost", host.Port, fingerprint);

            var response = await client.Get("/hello");

            Assert.Equal(200, response.StatusCode);

            var seen = Assert.Single(probe.Seen);

            Assert.Equal(fingerprint, seen);
            Assert.Equal(text, seen!.AkamaiText);
        }

        [Fact]
        public async Task Every_Exchange_Of_A_Connection_Gets_The_Same_Fingerprint()
        {
            var probe = new ClientH2FingerprintProbeAction();

            await using var host = await InProcessHost.Create(suppressLogging: true);
            await using var proxy = StartProxy(out var endPoint, new Rule(probe, AnyFilter.Default));

            await using var client = await H2ShapedClient.Connect(
                endPoint, "localhost", host.Port, Create(Firefox, 42, false, 3));

            for (var i = 0; i < 3; i++) {
                Assert.Equal(200, (await client.Get("/hello")).StatusCode);
            }

            var seen = probe.Seen.ToArray();

            Assert.Equal(3, seen.Length);
            Assert.Equal(3, seen[0]!.FirstStreamIdentifier);
            Assert.All(seen, fingerprint => Assert.Same(seen[0], fingerprint));
        }

        [Fact]
        public async Task Two_Connections_Have_Each_Their_Fingerprint()
        {
            var probe = new ClientH2FingerprintProbeAction();

            await using var host = await InProcessHost.Create(suppressLogging: true);
            await using var proxy = StartProxy(out var endPoint, new Rule(probe, AnyFilter.Default));

            await using (var chromium = await H2ShapedClient.Connect(
                             endPoint, "localhost", host.Port, ChromiumFingerprint)) {
                await chromium.Get("/hello");
            }

            await using (var firefox = await H2ShapedClient.Connect(
                             endPoint, "localhost", host.Port, Create(Firefox, 42, false, 3))) {
                await firefox.Get("/hello");
            }

            Assert.Equal(new[] { Chromium, Firefox }, probe.Seen.Select(f => f!.AkamaiText));
        }

        /// <summary>
        ///     The fingerprint is there for the rules that run when the authority of the exchange
        ///     is known, the earliest ones.
        /// </summary>
        [Fact]
        public async Task A_Filter_On_The_Authority_Reads_It_From_The_First_Request()
        {
            await using var host = await InProcessHost.Create(suppressLogging: true);

            await using var proxy = StartProxy(out var endPoint, new Rule(
                new AddResponseHeaderAction("x-h2-fingerprint-known", "yes"),
                new FilterCollection(new ClientH2FingerprintProbeFilter())));

            await using var client = await H2ShapedClient.Connect(
                endPoint, "localhost", host.Port, ChromiumFingerprint);

            var first = await client.Get("/hello");
            var second = await client.Get("/hello");

            Assert.Contains(first.Headers, h => h.Key == "x-h2-fingerprint-known" && h.Value == "yes");
            Assert.Contains(second.Headers, h => h.Key == "x-h2-fingerprint-known" && h.Value == "yes");
        }

        [Fact]
        public async Task Without_A_Rule_That_Declares_It_Nothing_Is_Collected()
        {
            var reader = new ClientH2FingerprintUndeclaredReaderAction();

            await using var host = await InProcessHost.Create(suppressLogging: true);
            await using var proxy = StartProxy(out var endPoint, new Rule(reader, AnyFilter.Default));

            await using var client = await H2ShapedClient.Connect(
                endPoint, "localhost", host.Port, ChromiumFingerprint);

            Assert.Equal(200, (await client.Get("/hello")).StatusCode);
            Assert.Null(Assert.Single(reader.Seen));
        }

        [Fact]
        public async Task A_Client_That_Speaks_Http11_Has_No_Fingerprint()
        {
            var probe = new ClientH2FingerprintProbeAction();

            await using var host = await InProcessHost.Create(suppressLogging: true);
            await using var proxy = StartProxy(out var endPoint, new Rule(probe, AnyFilter.Default));

            using var client = Socks5ClientFactory.Create(endPoint, httpVersion: HttpVersion.Version11);
            using var response = await client.GetAsync($"{host.BaseUrl}/hello");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Null(Assert.Single(probe.Seen));
        }

        [Fact]
        public async Task A_Socks5_Client_Is_Read_As_Well()
        {
            var probe = new ClientH2FingerprintProbeAction();

            await using var host = await InProcessHost.Create(suppressLogging: true);
            await using var proxy = StartProxy(out var endPoint, new Rule(probe, AnyFilter.Default));

            using var client = Socks5ClientFactory.Create(endPoint, httpVersion: HttpVersion.Version20);

            for (var i = 0; i < 2; i++) {
                using var response = await client.GetAsync($"{host.BaseUrl}/hello");

                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal(HttpVersion.Version20, response.Version);
            }

            var seen = probe.Seen.ToArray();

            Assert.Equal(2, seen.Length);
            Assert.NotNull(seen[0]);
            Assert.NotEmpty(seen[0]!.Settings);
            Assert.Equal(1, seen[0]!.FirstStreamIdentifier);
            Assert.Same(seen[0], seen[1]);
        }

        [Fact]
        public async Task A_Reverse_Proxy_Client_Is_Read_As_Well()
        {
            var probe = new ClientH2FingerprintProbeAction();
            var fingerprint = Create(Firefox, 42, false, 3);

            await using var host = await InProcessHost.Create(suppressLogging: true);

            var setting = FluxzySetting.CreateLocalRandomPort();

            setting.SetReverseMode(true);
            setting.SetReverseModeForcedPort(host.Port);
            setting.SetServeH2(true);
            setting.AddAlterationRules(new SkipRemoteCertificateValidationAction(), AnyFilter.Default);
            setting.AddAlterationRules(new Rule(probe, AnyFilter.Default));

            await using var proxy = new Proxy(setting);

            var endPoint = proxy.Run().First();

            await using var client = await H2ShapedClient.ConnectDirect(
                new IPEndPoint(IPAddress.Loopback, endPoint.Port), "localhost", fingerprint);

            var response = await client.Get("/hello");

            Assert.Equal(200, response.StatusCode);
            Assert.Equal(fingerprint, Assert.Single(probe.Seen));
        }

        /// <summary>
        ///     The two fingerprints of a client are held by the same state of its connection.
        /// </summary>
        [Fact]
        public async Task The_Tls_Fingerprint_And_The_H2_Fingerprint_Are_Collected_Together()
        {
            var h2Probe = new ClientH2FingerprintProbeAction();
            var tlsProbe = new ClientHelloProbeAction(ClientHelloCaptureMode.InHandshake);

            await using var host = await InProcessHost.Create(suppressLogging: true);

            await using var proxy = StartProxy(out var endPoint,
                new Rule(tlsProbe, AnyFilter.Default), new Rule(h2Probe, AnyFilter.Default));

            await using var client = await H2ShapedClient.Connect(
                endPoint, "localhost", host.Port, ChromiumFingerprint);

            Assert.Equal(200, (await client.Get("/hello")).StatusCode);
            Assert.Equal(200, (await client.Get("/hello")).StatusCode);

            Assert.All(h2Probe.Seen, fingerprint => Assert.Equal(ChromiumFingerprint, fingerprint));
            Assert.Equal(2, h2Probe.Seen.Count);

            Assert.Equal(2, tlsProbe.Seen.Count);
            Assert.All(tlsProbe.Seen, Assert.NotNull);
        }

        /// <summary>
        ///     A client that sends more than a fingerprint holds is served, without a fingerprint.
        /// </summary>
        [Fact]
        public async Task A_First_Flight_Too_Large_For_A_Fingerprint_Is_Served_Without_One()
        {
            var probe = new ClientH2FingerprintProbeAction();

            // The fingerprint cannot hold them: the client is given the bytes directly.
            var settings = string.Join(";", Enumerable.Range(0, H2Fingerprint.MaxEntryCount).Select(i => $"{100 + i}:1"));
            var fingerprint = H2Fingerprint.Parse($"{settings}|0|0|m,a,s,p");

            await using var host = await InProcessHost.Create(suppressLogging: true);
            await using var proxy = StartProxy(out var endPoint, new Rule(probe, AnyFilter.Default));

            await using var client = await H2ShapedClient.Connect(
                endPoint, "localhost", host.Port, fingerprint, extraSettings: new[] { new H2SettingValue(999, 1) });

            Assert.Equal(200, (await client.Get("/hello")).StatusCode);
            Assert.Null(Assert.Single(probe.Seen));
        }

        private static Proxy StartProxy(out IPEndPoint endPoint, params Rule[] rules)
        {
            var setting = FluxzySetting.CreateLocalRandomPort();

            setting.SetServeH2(true);
            setting.AddAlterationRules(new SkipRemoteCertificateValidationAction(), AnyFilter.Default);
            setting.AddAlterationRules(rules);

            var proxy = new Proxy(setting);

            endPoint = proxy.Run().First();

            return proxy;
        }
    }
}
