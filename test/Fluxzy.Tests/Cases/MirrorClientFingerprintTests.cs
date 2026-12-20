// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Fluxzy.Clients.Ssl;
using Fluxzy.Clients.Ssl.BouncyCastle;
using Fluxzy.Clients.Ssl.Mirror;
using Fluxzy.Core;
using Fluxzy.Core.ClientHello;
using Fluxzy.Rules;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Fluxzy.Tests._Fixtures;
using Fluxzy.Tests.UnitTests.ClientHello;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Xunit;

namespace Fluxzy.Tests.Cases
{
    /// <summary>
    ///     A client goes through the proxy with the ClientHello of a captured client, and the
    ///     remote says which ClientHello opened the connection the request came through.
    /// </summary>
    public class MirrorClientFingerprintTests
    {
        private const string ClientJa4Header = "x-client-ja4";

        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        private static TlsClientHelloFingerprint Capture(string name)
        {
            return ClientHelloCapturesTests.Fingerprint(ClientHelloCapturesTests.ReadCapture(name))!;
        }

        /// <summary>
        ///     The settings of a client that sends everything the captured client sends.
        /// </summary>
        private static AdvancedTlsSettings ClientOf(string name)
        {
            return new AdvancedTlsSettings {
                ClientHelloMirror = ClientHelloMirror.Create(Capture(name), BouncyCastleCapabilities.Instance, true)
            };
        }

        private static void MirrorEveryClient(FluxzySetting setting)
        {
            setting.AddAlterationRules(new MirrorClientFingerprintAction(), AnyFilter.Default);

            // Gives the client the JA4 the proxy read from its ClientHello.
            setting.AddAlterationRules(
                new AddResponseHeaderAction(ClientJa4Header, "${user.ja4}"),
                new TlsClientFingerprintFilter("(?<ja4>.+)", StringSelectorOperation.Regex));
        }

        private static async Task<(ShapedResponse Response, UpstreamSeen Seen)> Get(
            UpstreamHelloSetup setup, AdvancedTlsSettings client, string path = "/")
        {
            var response = await TlsShapedClient.Get(setup.ProxyEndPoint, "localhost", setup.HostPort, path, client);

            Assert.True(response.StatusCode == 200, response.Body);

            return (response, JsonSerializer.Deserialize<UpstreamSeen>(response.Body, Json)!);
        }

        [Theory]
        [InlineData("chrome", "HTTP/2")]
        [InlineData("java-jsse", "HTTP/1.1")]
        [InlineData("node-tls", "HTTP/1.1")]
        [InlineData("curl-tls12-http11", "HTTP/1.1")]
        [InlineData("python-ssl", "HTTP/1.1")]
        [InlineData("firefox", "HTTP/2")]
        [InlineData("gnutls-cli", "HTTP/1.1")]
        public async Task The_Remote_Sees_The_Ja4_Of_The_Client(string name, string upstreamProtocol)
        {
            await using var setup = await UpstreamHelloSetup.Start(HttpProtocols.Http1AndHttp2, MirrorEveryClient);

            var (response, seen) = await Get(setup, ClientOf(name));

            Assert.Equal(Capture(name).Ja4, response.Headers[ClientJa4Header]);
            Assert.Equal(Capture(name).Ja4, seen.Ja4);

            // ALPN follows the client: one that does not offer h2 does not get it upstream.
            Assert.Equal(upstreamProtocol, seen.Protocol);
        }

        [Theory]
        [InlineData("chrome")]
        [InlineData("java-jsse")]
        [InlineData("node-tls")]
        public async Task The_Remote_Sees_The_Ja3_Of_A_Client_Fluxzy_Negotiates_All_Of(string name)
        {
            await using var setup = await UpstreamHelloSetup.Start(HttpProtocols.Http1AndHttp2, MirrorEveryClient);

            var (_, seen) = await Get(setup, ClientOf(name));

            Assert.Equal(Capture(name).Ja3, seen.Ja3);
        }

        [Fact]
        public async Task Without_The_Action_The_Remote_Sees_Fluxzy()
        {
            await using var setup = await UpstreamHelloSetup.Start(HttpProtocols.Http1AndHttp2, _ => { });

            var (_, chrome) = await Get(setup, ClientOf("chrome"));
            var (_, node) = await Get(setup, ClientOf("node-tls"));

            Assert.NotEqual(Capture("chrome").Ja4, chrome.Ja4);
            Assert.NotEqual(Capture("node-tls").Ja4, node.Ja4);
            Assert.Equal(chrome.Ja4, node.Ja4);
        }

        [Fact]
        public async Task The_Filter_Of_The_Rule_Selects_The_Clients_That_Are_Mirrored()
        {
            var chrome = Capture("chrome");

            await using var setup = await UpstreamHelloSetup.Start(HttpProtocols.Http1AndHttp2, setting =>
                setting.AddAlterationRules(
                    new MirrorClientFingerprintAction(), new TlsClientFingerprintFilter(chrome.Ja4)));

            var (_, seenForChrome) = await Get(setup, ClientOf("chrome"));
            var (_, seenForNode) = await Get(setup, ClientOf("node-tls"));

            Assert.Equal(chrome.Ja4, seenForChrome.Ja4);
            Assert.NotEqual(Capture("node-tls").Ja4, seenForNode.Ja4);
            Assert.NotEqual(chrome.Ja4, seenForNode.Ja4);
        }

        [Fact]
        public async Task The_Rule_Can_Come_From_Yaml()
        {
            const string yaml = """
                                rules:
                                  - filter:
                                      typeKind: TlsClientNameFilter
                                      pattern: Chrome
                                    action:
                                      typeKind: MirrorClientFingerprintAction
                                """;

            await using var setup = await UpstreamHelloSetup.Start(HttpProtocols.Http1AndHttp2,
                setting => setting.AddAlterationRules(yaml));

            var (_, seenForChrome) = await Get(setup, ClientOf("chrome"));
            var (_, seenForNode) = await Get(setup, ClientOf("node-tls"));

            Assert.Equal(Capture("chrome").Ja4, seenForChrome.Ja4);
            Assert.NotEqual(Capture("node-tls").Ja4, seenForNode.Ja4);
        }

        [Fact]
        public async Task Clients_With_The_Same_Fingerprint_Share_An_Upstream_Connection()
        {
            await using var setup = await UpstreamHelloSetup.Start(HttpProtocols.Http1AndHttp2, MirrorEveryClient);

            // Two downstream connections each.
            var (_, chromeFirst) = await Get(setup, ClientOf("chrome"), "/1");
            var (_, chromeSecond) = await Get(setup, ClientOf("chrome"), "/2");
            var (_, javaFirst) = await Get(setup, ClientOf("java-jsse"), "/3");
            var (_, chromeThird) = await Get(setup, ClientOf("chrome"), "/4");

            Assert.Equal(chromeFirst.ConnectionId, chromeSecond.ConnectionId);
            Assert.Equal(chromeFirst.ConnectionId, chromeThird.ConnectionId);
            Assert.NotEqual(chromeFirst.ConnectionId, javaFirst.ConnectionId);

            Assert.Equal(Capture("chrome").Ja4, chromeThird.Ja4);
            Assert.Equal(Capture("java-jsse").Ja4, javaFirst.Ja4);
        }

        [Fact]
        public async Task A_Client_That_Is_Not_Mirrored_Does_Not_Reuse_A_Mirrored_Connection()
        {
            var chrome = Capture("chrome");

            await using var setup = await UpstreamHelloSetup.Start(HttpProtocols.Http1AndHttp2, setting =>
                setting.AddAlterationRules(
                    new MirrorClientFingerprintAction(), new TlsClientFingerprintFilter(chrome.Ja4)));

            var (_, mirrored) = await Get(setup, ClientOf("chrome"));
            var plain = await setup.Get("/plain");
            var (_, mirroredAgain) = await Get(setup, ClientOf("chrome"));

            Assert.NotEqual(mirrored.ConnectionId, plain.ConnectionId);
            Assert.NotEqual(chrome.Ja4, plain.Ja4);
            Assert.Equal(mirrored.ConnectionId, mirroredAgain.ConnectionId);
        }

        [Fact]
        public async Task BestEffort_Leaves_Out_What_Fluxzy_Cannot_Negotiate()
        {
            await using var setup = await UpstreamHelloSetup.Start(HttpProtocols.Http1AndHttp2, MirrorEveryClient);

            var curl = Capture("curl-openssl");
            var (response, seen) = await Get(setup, ClientOf("curl-openssl"));

            // The proxy did read the ClientHello of curl, post_handshake_auth included.
            Assert.Equal(curl.Ja4, response.Headers[ClientJa4Header]);
            Assert.Contains("49", curl.Ja3.Split(',')[2].Split('-'));

            Assert.NotEqual(curl.Ja4, seen.Ja4);
            Assert.Equal(curl.Ja3.Split(',')[1], seen.Ciphers);
            Assert.DoesNotContain("49", seen.Ja3.Split(',')[2].Split('-'));
        }

        [Theory]
        [InlineData("firefox")]
        [InlineData("curl-openssl")]
        [InlineData("gnutls-cli")]
        public async Task Exact_Offers_What_Fluxzy_Cannot_Negotiate(string name)
        {
            await using var setup = await UpstreamHelloSetup.Start(HttpProtocols.Http1AndHttp2, setting => {
                setting.SetFingerprintMirrorPolicy(FingerprintMirrorPolicy.Exact);
                MirrorEveryClient(setting);
            });

            var (_, seen) = await Get(setup, ClientOf(name));

            Assert.Equal(Capture(name).Ja4, seen.Ja4);
            Assert.Equal(Capture(name).Ja3, seen.Ja3);
        }

        [Fact]
        public async Task BestEffort_Uses_The_ClientHello_Of_Fluxzy_For_A_Client_That_Sent_None()
        {
            await using var setup = await UpstreamHelloSetup.Start(HttpProtocols.Http1AndHttp2, _ => { });
            await using var mirroring = await StartForwardingToHttps(setup, FingerprintMirrorPolicy.BestEffort);

            using var response = await mirroring.Client.GetAsync("http://plain.fluxzy.test/");

            Assert.Equal(200, (int) response.StatusCode);

            var seen = JsonSerializer.Deserialize<UpstreamSeen>(await response.Content.ReadAsStringAsync(), Json)!;

            // The extensions of the engine of the operating system depend on whether it resumes
            // a session: its cipher suites do not.
            Assert.Equal((await setup.Get("/")).Ciphers, seen.Ciphers);
        }

        [Fact]
        public async Task Exact_Answers_528_To_A_Client_That_Sent_No_ClientHello()
        {
            await using var setup = await UpstreamHelloSetup.Start(HttpProtocols.Http1AndHttp2, _ => { });
            await using var mirroring = await StartForwardingToHttps(setup, FingerprintMirrorPolicy.Exact);

            using var response = await mirroring.Client.GetAsync("http://plain.fluxzy.test/");

            Assert.Equal(528, (int) response.StatusCode);

            Assert.Equal(NetworkErrorCodes.TlsFingerprintMirrorFailed,
                response.Headers.GetValues("x-fluxzy-network-error").Single());

            var body = await response.Content.ReadAsStringAsync();

            Assert.Contains("The TLS fingerprint of the client cannot be presented to localhost", body);
            Assert.Contains("The client sent no ClientHello on this connection", body);
        }

        /// <summary>
        ///     A proxy that sends plain HTTP requests to the HTTPS server of
        ///     <paramref name="setup" />: an upstream TLS connection for a client that did no TLS.
        /// </summary>
        private static async Task<ForwardingProxy> StartForwardingToHttps(
            UpstreamHelloSetup setup, FingerprintMirrorPolicy policy)
        {
            var setting = FluxzySetting.CreateLocalRandomPort();

            setting.SetFingerprintMirrorPolicy(policy);
            setting.AddAlterationRules(new SkipRemoteCertificateValidationAction(), AnyFilter.Default);
            setting.AddAlterationRules(new ForwardAction($"https://localhost:{setup.HostPort}"), AnyFilter.Default);
            setting.AddAlterationRules(new MirrorClientFingerprintAction(), AnyFilter.Default);

            var proxy = new Proxy(setting);
            var endPoint = proxy.Run().First();

            var client = new HttpClient(new HttpClientHandler {
                Proxy = new System.Net.WebProxy($"http://{endPoint}")
            });

            return new ForwardingProxy(proxy, client);
        }

        private sealed class ForwardingProxy : IAsyncDisposable
        {
            private readonly Proxy _proxy;

            public ForwardingProxy(Proxy proxy, HttpClient client)
            {
                _proxy = proxy;
                Client = client;
            }

            public HttpClient Client { get; }

            public async ValueTask DisposeAsync()
            {
                Client.Dispose();
                await _proxy.DisposeAsync();
            }
        }
    }
}
