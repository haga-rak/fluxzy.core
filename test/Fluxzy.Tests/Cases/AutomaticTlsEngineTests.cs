// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Fluxzy.Clients.DotNetBridge;
using Fluxzy.Clients.Ssl;
using Fluxzy.Core;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters.RequestFilters;
using Fluxzy.Tests._Fixtures;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Xunit;

namespace Fluxzy.Tests.Cases
{
    /// <summary>
    ///     A rule that sets a TLS fingerprint works without enabling BouncyCastle: the connection
    ///     that carries the fingerprint goes through it, the others stay on the engine of the
    ///     operating system. The remote is a local server that reports the ClientHello it received.
    /// </summary>
    public class AutomaticTlsEngineTests
    {
        private const string Profile = "Chrome_Windows_131";

        private const string Ja3 =
            "771,4865-4866-4867-49195-49199-49196-49200-52393-52392,0-23-65281-10-11-35-16-5-13-51-45-43,29-23-24,0";

        public static TheoryData<HttpProtocols, string> Protocols => new() {
            { HttpProtocols.Http1AndHttp2, "HTTP/2" },
            { HttpProtocols.Http1, "HTTP/1.1" }
        };

        [Theory]
        [MemberData(nameof(Protocols))]
        public async Task Impersonate_Applies_Without_Enabling_BouncyCastle(
            HttpProtocols protocols, string expectedProtocol)
        {
            await using var setup = await UpstreamHelloSetup.Start(protocols, setting => setting
                .AddAlterationRulesForAny(new ImpersonateAction(Profile)));

            var seen = await setup.Get("/");

            Assert.Equal(expectedProtocol, seen.Protocol);
            Assert.Equal(CiphersOf(Profile), seen.Ciphers);
        }

        [Fact]
        public async Task SetJa3_Applies_Without_Enabling_BouncyCastle()
        {
            await using var setup = await UpstreamHelloSetup.Start(HttpProtocols.Http1AndHttp2, setting => setting
                .AddAlterationRulesForAny(new SetJa3FingerPrintAction(Ja3)));

            var seen = await setup.Get("/");

            Assert.Equal(Ja3.Split(',')[1], seen.Ciphers);
        }

        [Theory]
        [MemberData(nameof(Protocols))]
        public async Task An_Exchange_Without_Fingerprint_Stays_On_The_Os_Engine(
            HttpProtocols protocols, string expectedProtocol)
        {
            // The cipher suites and not the whole ClientHello: the engine of the operating system
            // does not send the same extensions when it resumes a session.
            var osEngineCiphers = (await HelloOf(protocols, _ => { })).Ciphers;

            var bouncyCastleCiphers =
                (await HelloOf(protocols, setting => setting.UseBouncyCastleSslEngine())).Ciphers;

            // Otherwise the test below could not tell the two engines apart.
            Assert.NotEqual(osEngineCiphers, bouncyCastleCiphers);

            await using var setup = await UpstreamHelloSetup.Start(protocols, setting => setting
                .AddAlterationRules(new ImpersonateAction(Profile), new PathFilter("/impersonated")));

            // On both sides of an impersonated exchange.
            var before = await setup.Get("/plain");
            var impersonated = await setup.Get("/impersonated");
            var after = await setup.Get("/plain");

            Assert.Equal(expectedProtocol, before.Protocol);
            Assert.Equal(osEngineCiphers, before.Ciphers);
            Assert.Equal(osEngineCiphers, after.Ciphers);
            Assert.Equal(CiphersOf(Profile), impersonated.Ciphers);
        }

        [Fact]
        public async Task BouncyCastle_Asked_For_Every_Connection_Serves_Every_Connection()
        {
            var protocols = HttpProtocols.Http1AndHttp2;
            var bouncyCastleHello = (await HelloOf(protocols, setting => setting.UseBouncyCastleSslEngine())).Ja3;

            await using var setup = await UpstreamHelloSetup.Start(protocols, setting => setting
                .UseBouncyCastleSslEngine()
                .AddAlterationRules(new ImpersonateAction(Profile), new PathFilter("/impersonated")));

            var plain = await setup.Get("/plain");
            var impersonated = await setup.Get("/impersonated");

            Assert.Equal(bouncyCastleHello, plain.Ja3);
            Assert.Equal(CiphersOf(Profile), impersonated.Ciphers);
        }

        [Theory]
        [InlineData("/plain")]
        [InlineData("/impersonated")]
        public async Task Both_Engines_Reject_A_Certificate_That_Is_Not_Trusted(string path)
        {
            // The certificate of the server is self-signed and its validation is not skipped.
            await using var setup = await UpstreamHelloSetup.Start(HttpProtocols.Http1AndHttp2,
                setting => setting
                    .AddAlterationRules(new ImpersonateAction(Profile), new PathFilter("/impersonated")),
                true);

            using var response = await setup.Client.GetAsync(path);

            Assert.Equal(528, (int) response.StatusCode);
            Assert.True(response.Headers.TryGetValues("x-fluxzy-network-error", out var values));
            Assert.Equal(NetworkErrorCodes.TlsCertUntrusted, values!.Single(), StringComparer.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task A_Handler_On_The_Os_Engine_Applies_A_Fingerprint()
        {
            await using var host = await UpstreamHelloSetup.StartHost(HttpProtocols.Http1AndHttp2);

            var configuration = ImpersonateConfigurationManager.Instance.LoadConfiguration(Profile)!;
            var fingerPrint = TlsFingerPrint.ParseFromImpersonateConfiguration(configuration);

            using var handler = new FluxzyDefaultHandler(SslProvider.OsDefault);

            handler.ConfigureContext = context => {
                context.SkipRemoteCertificateValidation = true;
                context.AdvancedTlsSettings.TlsFingerPrint = fingerPrint;
            };

            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };

            var seen = await client.GetFromJsonAsync<UpstreamSeen>($"{host.BaseUrl}/");

            Assert.Equal(CiphersOf(Profile), seen!.Ciphers);
        }

        private static async Task<UpstreamSeen> HelloOf(HttpProtocols protocols, Action<FluxzySetting> configure)
        {
            await using var setup = await UpstreamHelloSetup.Start(protocols, configure);

            return await setup.Get("/");
        }

        private static string CiphersOf(string profile)
        {
            var configuration = ImpersonateConfigurationManager.Instance.LoadConfiguration(profile)!;

            return configuration.NetworkSettings.Ja3FingerPrint.Split(',')[1];
        }
    }
}
