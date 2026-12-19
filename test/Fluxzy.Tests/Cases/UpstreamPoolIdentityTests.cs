// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Fluxzy.Clients.Ssl;
using Fluxzy.Core.ClientHello;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Fluxzy.Rules.Filters.RequestFilters;
using Fluxzy.Tests._Fixtures;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Http;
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
        private const string Ja3Key = "fluxzy.test.ja3";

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
            await using var setup = await Start(protocols, setting => setting
                .AddAlterationRules(new ImpersonateAction(Profile), new PathFilter("/impersonated")));

            // The plain exchange comes first: it creates the connection that the impersonated
            // one used to be served by.
            var plain = await setup.Get("/plain");
            var impersonated = await setup.Get("/impersonated");

            Assert.Equal(expectedProtocol, plain.Protocol);
            Assert.Equal(expectedProtocol, impersonated.Protocol);

            Assert.NotEqual(plain.ConnectionId, impersonated.ConnectionId);
            Assert.Equal(CiphersOf(Profile), CiphersOf(impersonated));
            Assert.NotEqual(CiphersOf(Profile), CiphersOf(plain));
        }

        [Theory]
        [MemberData(nameof(Protocols))]
        public async Task A_Plain_Exchange_Is_Not_Served_By_An_Impersonated_Connection(
            HttpProtocols protocols, string expectedProtocol)
        {
            await using var setup = await Start(protocols, setting => setting
                .AddAlterationRules(new ImpersonateAction(Profile), new PathFilter("/impersonated")));

            var impersonated = await setup.Get("/impersonated");
            var plain = await setup.Get("/plain");

            Assert.Equal(expectedProtocol, plain.Protocol);

            Assert.NotEqual(plain.ConnectionId, impersonated.ConnectionId);
            Assert.Equal(CiphersOf(Profile), CiphersOf(impersonated));
            Assert.NotEqual(CiphersOf(Profile), CiphersOf(plain));
        }

        [Theory]
        [MemberData(nameof(Protocols))]
        public async Task Each_Kind_Of_Exchange_Keeps_Reusing_Its_Own_Connection(
            HttpProtocols protocols, string expectedProtocol)
        {
            await using var setup = await Start(protocols, setting => setting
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
            await using var setup = await Start(protocols, setting => setting
                .AddAlterationRules(new ImpersonateAction(Profile), new PathFilter("/first"))
                .AddAlterationRules(new ImpersonateAction(OtherProfile), new PathFilter("/second")));

            var first = await setup.Get("/first");
            var second = await setup.Get("/second");
            var firstAgain = await setup.Get("/first");

            Assert.Equal(expectedProtocol, first.Protocol);

            Assert.NotEqual(first.ConnectionId, second.ConnectionId);
            Assert.Equal(first.ConnectionId, firstAgain.ConnectionId);
            Assert.Equal(CiphersOf(Profile), CiphersOf(first));
            Assert.Equal(CiphersOf(OtherProfile), CiphersOf(second));
        }

        [Theory]
        [MemberData(nameof(Protocols))]
        public async Task Two_Rules_With_The_Same_Profile_Share_A_Connection(
            HttpProtocols protocols, string expectedProtocol)
        {
            // Two actions, so two fingerprint instances that describe the same ClientHello.
            await using var setup = await Start(protocols, setting => setting
                .AddAlterationRules(new ImpersonateAction(Profile), new PathFilter("/first"))
                .AddAlterationRules(new ImpersonateAction(Profile), new PathFilter("/second")));

            var first = await setup.Get("/first");
            var second = await setup.Get("/second");

            Assert.Equal(expectedProtocol, first.Protocol);
            Assert.Equal(first.ConnectionId, second.ConnectionId);
            Assert.Equal(CiphersOf(Profile), CiphersOf(second));
        }

        [Theory]
        [MemberData(nameof(Protocols))]
        public async Task Without_Any_Fingerprint_Rule_All_Exchanges_Share_A_Connection(
            HttpProtocols protocols, string expectedProtocol)
        {
            await using var setup = await Start(protocols, _ => { });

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
            await using var setup = await Start(HttpProtocols.Http1AndHttp2, setting => setting
                .AddAlterationRules(new ImpersonateAction(Profile), new PathFilter("/impersonated")));

            var requests = Enumerable.Range(0, 40)
                                     .Select(i => i % 2 == 0 ? "/impersonated" : "/plain")
                                     .Select(path => (Path: path, Seen: setup.Get(path)))
                                     .ToList();

            await Task.WhenAll(requests.Select(r => r.Seen));

            foreach (var (path, seen) in requests) {
                var isImpersonated = CiphersOf(await seen) == CiphersOf(Profile);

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
            await using var setup = await Start(protocols, setting => setting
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
            Assert.Equal(CiphersOf(Profile), CiphersOf(impersonatedAfter));
        }

        private static string CiphersOf(UpstreamSeen seen)
        {
            return seen.Ja3.Split(',')[1];
        }

        private static string CiphersOf(string profile)
        {
            var configuration = ImpersonateConfigurationManager.Instance.LoadConfiguration(profile)!;

            return configuration.NetworkSettings.Ja3FingerPrint.Split(',')[1];
        }

        private static async Task<Setup> Start(HttpProtocols protocols, Action<FluxzySetting> configure)
        {
            var host = await InProcessHost.Create(
                app => app.MapGet("/{**path}", (HttpContext context) => {
                    if (context.Request.Path.Value!.EndsWith("/abort", StringComparison.Ordinal)) {
                        context.Features.Get<IConnectionLifetimeFeature>()!.Abort();

                        return Results.Empty;
                    }

                    var items = context.Features.Get<IConnectionItemsFeature>()!.Items;

                    return Results.Json(new UpstreamSeen(
                        context.Connection.Id, (string) items[Ja3Key]!, context.Request.Protocol));
                }),
                true,
                protocols,
                kestrel => kestrel.ConfigureHttpsDefaults(https =>
                    https.TlsClientHelloBytesCallback = (connection, clientHello) =>
                        connection.Items[Ja3Key] = ReadJa3(clientHello.ToArray())));

            var setting = FluxzySetting.CreateLocalRandomPort();

            setting.UseBouncyCastleSslEngine();
            setting.AddAlterationRules(new SkipRemoteCertificateValidationAction(), AnyFilter.Default);

            configure(setting);

            var proxy = new Proxy(setting);
            var client = Socks5ClientFactory.Create(proxy.Run().First());

            client.BaseAddress = new Uri(host.BaseUrl);

            return new Setup(host, proxy, client);
        }

        private static string ReadJa3(byte[] records)
        {
            if (ClientHelloFraming.Inspect(records, out var frame) != ClientHelloParseStatus.Success)
                throw new InvalidOperationException("The server did not receive a whole ClientHello");

            Span<byte> scratch = new byte[frame.HandshakeLength];

            if (!ClientHelloFraming.TryGetHandshake(records, frame, scratch, out var handshake)
                || ClientHelloParser.TryParse(handshake, out var view) != ClientHelloParseStatus.Success)
                throw new InvalidOperationException("The server received a ClientHello it cannot read");

            return TlsClientHelloFingerprint.Create(view).Ja3;
        }

        private sealed record UpstreamSeen(string ConnectionId, string Ja3, string Protocol);

        private sealed class Setup : IAsyncDisposable
        {
            private readonly HttpClient _client;
            private readonly InProcessHost _host;
            private readonly Proxy _proxy;

            public Setup(InProcessHost host, Proxy proxy, HttpClient client)
            {
                _host = host;
                _proxy = proxy;
                _client = client;
            }

            public async Task<UpstreamSeen> Get(string path)
            {
                using var response = await _client.GetAsync(path);

                response.EnsureSuccessStatusCode();

                return (await response.Content.ReadFromJsonAsync<UpstreamSeen>())!;
            }

            /// <summary>
            ///     Sends a request whose outcome does not matter.
            /// </summary>
            public async Task Send(string path)
            {
                try {
                    using var _ = await _client.GetAsync(path);
                }
                catch (HttpRequestException) {
                }
            }

            /// <summary>
            ///     The proxy learns that an upstream connection died when its read loop ends,
            ///     which can be after the next request has been handed to it.
            /// </summary>
            public async Task<UpstreamSeen> GetWhenAvailable(string path)
            {
                for (var attempt = 0; ; attempt++) {
                    try {
                        return await Get(path);
                    }
                    catch (HttpRequestException) when (attempt < 20) {
                        await Task.Delay(50);
                    }
                }
            }

            public async ValueTask DisposeAsync()
            {
                _client.Dispose();
                await _proxy.DisposeAsync();
                await _host.DisposeAsync();
            }
        }
    }
}
