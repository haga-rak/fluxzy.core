// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Linq;
using System.Threading.Tasks;
using Fluxzy.Clients.Ssl;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters.RequestFilters;
using Fluxzy.Tests._Fixtures;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Xunit;

namespace Fluxzy.Tests.Cases
{
    /// <summary>
    ///     An exchange must be served by an upstream connection that was opened the way that
    ///     exchange asked: an impersonated exchange and a plain one to the same host cannot share
    ///     a connection. The remote here is a local server that reports, for each request, the
    ///     connection it came through and the ClientHello that opened this connection.
    /// </summary>
    public class UpstreamPoolIdentityTests
    {
        private const string Profile = "Chrome_Windows_131";

        private const string OtherProfile = "Firefox_Windows_133";

        public static TheoryData<HttpProtocols, string> Protocols => new() {
            { HttpProtocols.Http1AndHttp2, "HTTP/2" },
            { HttpProtocols.Http1, "HTTP/1.1" }
        };

        [Theory]
        [MemberData(nameof(Protocols))]
        public async Task Impersonated_And_Plain_Exchanges_Do_Not_Share_A_Connection(
            HttpProtocols protocols, string expectedProtocol)
        {
            await using var setup = await UpstreamHelloSetup.Start(protocols, setting => setting
                .AddAlterationRules(new ImpersonateAction(Profile), new PathFilter("/impersonated")));

            // The plain exchange comes first: it creates the connection that the impersonated
            // one used to be served by.
            var plain = await setup.Get("/plain");
            var impersonated = await setup.Get("/impersonated");

            Assert.Equal(expectedProtocol, plain.Protocol);
            Assert.Equal(expectedProtocol, impersonated.Protocol);

            Assert.NotEqual(plain.ConnectionId, impersonated.ConnectionId);
            Assert.Equal(CiphersOf(Profile), impersonated.Ciphers);
            Assert.NotEqual(CiphersOf(Profile), plain.Ciphers);
        }

        [Theory]
        [MemberData(nameof(Protocols))]
        public async Task A_Plain_Exchange_Is_Not_Served_By_An_Impersonated_Connection(
            HttpProtocols protocols, string expectedProtocol)
        {
            await using var setup = await UpstreamHelloSetup.Start(protocols, setting => setting
                .AddAlterationRules(new ImpersonateAction(Profile), new PathFilter("/impersonated")));

            var impersonated = await setup.Get("/impersonated");
            var plain = await setup.Get("/plain");

            Assert.Equal(expectedProtocol, plain.Protocol);

            Assert.NotEqual(plain.ConnectionId, impersonated.ConnectionId);
            Assert.Equal(CiphersOf(Profile), impersonated.Ciphers);
            Assert.NotEqual(CiphersOf(Profile), plain.Ciphers);
        }

        [Theory]
        [MemberData(nameof(Protocols))]
        public async Task Each_Kind_Of_Exchange_Keeps_Reusing_Its_Own_Connection(
            HttpProtocols protocols, string expectedProtocol)
        {
            await using var setup = await UpstreamHelloSetup.Start(protocols, setting => setting
                .AddAlterationRules(new ImpersonateAction(Profile), new PathFilter("/impersonated")));

            var plain = await setup.Get("/plain");
            var impersonated = await setup.Get("/impersonated");

            for (var i = 0; i < 4; i++) {
                var nextPlain = await setup.Get("/plain");
                var nextImpersonated = await setup.Get("/impersonated");

                Assert.Equal(expectedProtocol, nextPlain.Protocol);
                Assert.Equal(plain.ConnectionId, nextPlain.ConnectionId);
                Assert.Equal(impersonated.ConnectionId, nextImpersonated.ConnectionId);
            }
        }

        [Theory]
        [MemberData(nameof(Protocols))]
        public async Task Two_Profiles_To_The_Same_Host_Do_Not_Share_A_Connection(
            HttpProtocols protocols, string expectedProtocol)
        {
            await using var setup = await UpstreamHelloSetup.Start(protocols, setting => setting
                .AddAlterationRules(new ImpersonateAction(Profile), new PathFilter("/first"))
                .AddAlterationRules(new ImpersonateAction(OtherProfile), new PathFilter("/second")));

            var first = await setup.Get("/first");
            var second = await setup.Get("/second");
            var firstAgain = await setup.Get("/first");

            Assert.Equal(expectedProtocol, first.Protocol);

            Assert.NotEqual(first.ConnectionId, second.ConnectionId);
            Assert.Equal(first.ConnectionId, firstAgain.ConnectionId);
            Assert.Equal(CiphersOf(Profile), first.Ciphers);
            Assert.Equal(CiphersOf(OtherProfile), second.Ciphers);
        }

        [Theory]
        [MemberData(nameof(Protocols))]
        public async Task Two_Rules_With_The_Same_Profile_Share_A_Connection(
            HttpProtocols protocols, string expectedProtocol)
        {
            // Two actions, so two fingerprint instances that describe the same ClientHello.
            await using var setup = await UpstreamHelloSetup.Start(protocols, setting => setting
                .AddAlterationRules(new ImpersonateAction(Profile), new PathFilter("/first"))
                .AddAlterationRules(new ImpersonateAction(Profile), new PathFilter("/second")));

            var first = await setup.Get("/first");
            var second = await setup.Get("/second");

            Assert.Equal(expectedProtocol, first.Protocol);
            Assert.Equal(first.ConnectionId, second.ConnectionId);
            Assert.Equal(CiphersOf(Profile), second.Ciphers);
        }

        [Theory]
        [MemberData(nameof(Protocols))]
        public async Task Without_Any_Fingerprint_Rule_All_Exchanges_Share_A_Connection(
            HttpProtocols protocols, string expectedProtocol)
        {
            await using var setup = await UpstreamHelloSetup.Start(protocols, _ => { });

            var first = await setup.Get("/first");
            var second = await setup.Get("/second");
            var third = await setup.Get("/third");

            Assert.Equal(expectedProtocol, first.Protocol);
            Assert.Equal(first.ConnectionId, second.ConnectionId);
            Assert.Equal(first.ConnectionId, third.ConnectionId);
        }

        [Fact]
        public async Task Concurrent_Exchanges_Of_Both_Kinds_Each_Reach_Their_Own_Connection()
        {
            await using var setup = await UpstreamHelloSetup.Start(HttpProtocols.Http1AndHttp2, setting => setting
                .AddAlterationRules(new ImpersonateAction(Profile), new PathFilter("/impersonated")));

            var requests = Enumerable.Range(0, 40)
                                     .Select(i => i % 2 == 0 ? "/impersonated" : "/plain")
                                     .Select(path => (Path: path, Seen: setup.Get(path)))
                                     .ToList();

            await Task.WhenAll(requests.Select(r => r.Seen));

            foreach (var (path, seen) in requests) {
                var isImpersonated = (await seen).Ciphers == CiphersOf(Profile);

                Assert.Equal(path == "/impersonated", isImpersonated);
            }

            // One HTTP/2 connection per kind, whatever the number of exchanges.
            Assert.Equal(2, requests.Select(r => r.Seen.Result.ConnectionId).Distinct().Count());
        }

        [Theory]
        [MemberData(nameof(Protocols))]
        public async Task A_Connection_That_Dies_Does_Not_Take_The_Other_One_With_It(
            HttpProtocols protocols, string expectedProtocol)
        {
            await using var setup = await UpstreamHelloSetup.Start(protocols, setting => setting
                .AddAlterationRules(new ImpersonateAction(Profile), new PathFilter("/impersonated")));

            var plain = await setup.Get("/plain");
            var impersonated = await setup.Get("/impersonated");

            // The server drops the connection this request came through.
            await setup.Send("/impersonated/abort");

            var plainAfter = await setup.Get("/plain");
            var impersonatedAfter = await setup.GetWhenAvailable("/impersonated");

            Assert.Equal(expectedProtocol, plainAfter.Protocol);

            Assert.Equal(plain.ConnectionId, plainAfter.ConnectionId);
            Assert.NotEqual(impersonated.ConnectionId, impersonatedAfter.ConnectionId);
            Assert.NotEqual(plain.ConnectionId, impersonatedAfter.ConnectionId);
            Assert.Equal(CiphersOf(Profile), impersonatedAfter.Ciphers);
        }

        private static string CiphersOf(string profile)
        {
            var configuration = ImpersonateConfigurationManager.Instance.LoadConfiguration(profile)!;

            return configuration.NetworkSettings.Ja3FingerPrint.Split(',')[1];
        }
    }
}
