// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Fluxzy.Certificates;
using Fluxzy.Core;
using Fluxzy.Core.ClientHello;
using Fluxzy.Rules;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Actions.HighLevelActions;
using Fluxzy.Rules.Filters;
using Fluxzy.Tests.UnitTests.ClientHello;
using Xunit;

namespace Fluxzy.Tests.Cases
{
    /// <summary>
    ///     The filters on the TLS fingerprint of the client, through a running proxy.
    /// </summary>
    public class TlsClientFilterTests
    {
        private const string TargetUrl = "https://fingerprint.fluxzy.test/";

        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

        // ----- A real client, responses mocked by the proxy -----

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Fingerprint_Filter_Sees_The_Ja4_Of_The_ClientHello_The_Client_Sent(bool http2)
        {
            await using var proxy = Start(setting => setting.SetServeH2(http2),
                new Rule(new AddResponseHeaderAction("x-ja4", "${user.ja4}"),
                    new TlsClientFingerprintFilter("(?<ja4>.+)", StringSelectorOperation.Regex)));

            using var client = new RecordingClient(proxy, http2);

            using var response = await client.Http.GetAsync(TargetUrl);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(client.SentJa4(), response.Headers.GetValues("x-ja4").Single());
        }

        [Fact]
        public async Task Fingerprint_Filter_Selects_Only_The_Client_With_That_Ja4()
        {
            var ja4 = await Ja4OfThisClient();
            var other = ja4[..^1] + (ja4[^1] == '0' ? '1' : '0');

            await using var proxy = Start(_ => { },
                new Rule(new AddResponseHeaderAction("x-mine", "yes"), new TlsClientFingerprintFilter(ja4)),
                new Rule(new AddResponseHeaderAction("x-other", "yes"), new TlsClientFingerprintFilter(other)),
                new Rule(new AddResponseHeaderAction("x-not-other", "yes"),
                    new TlsClientFingerprintFilter(other) { Inverted = true }));

            using var client = new RecordingClient(proxy, false);
            using var response = await client.Http.GetAsync(TargetUrl);

            Assert.True(response.Headers.Contains("x-mine"));
            Assert.False(response.Headers.Contains("x-other"));
            Assert.True(response.Headers.Contains("x-not-other"));
        }

        [Fact]
        public async Task Fingerprint_Filter_Never_Selects_A_Plain_Http_Exchange()
        {
            await using var proxy = Start(_ => { },
                new Rule(new AddResponseHeaderAction("x-tls", "yes"),
                    new TlsClientFingerprintFilter(".*", StringSelectorOperation.Regex)),
                new Rule(new AddResponseHeaderAction("x-no-tls", "yes"),
                    new TlsClientFingerprintFilter(".*", StringSelectorOperation.Regex) { Inverted = true }));

            using var client = new RecordingClient(proxy, false);
            using var response = await client.Http.GetAsync("http://fingerprint.fluxzy.test/");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.False(response.Headers.Contains("x-tls"));
            Assert.True(response.Headers.Contains("x-no-tls"));
        }

        [Fact]
        public async Task Name_Filter_Follows_The_Database_While_The_Proxy_Runs()
        {
            var ja4 = await Ja4OfThisClient();

            await using var proxy = Start(_ => { },
                new Rule(new AddResponseHeaderAction("x-agent", "yes"), new TlsClientNameFilter("My monitoring agent")));

            using var client = new RecordingClient(proxy, false);

            async Task<bool> IsNamed()
            {
                using var response = await client.Http.GetAsync(TargetUrl);

                Assert.Equal(HttpStatusCode.OK, response.StatusCode);

                return response.Headers.Contains("x-agent");
            }

            // The built-in database does not know this name.
            Assert.False(await IsNamed());

            proxy.Proxy.StartupSetting.SetTlsClientDatabase(
                TlsClientDatabase.BuiltIn.With(new TlsClientEntry(ja4, "My monitoring agent", "Test")));

            Assert.True(await IsNamed());

            proxy.Proxy.StartupSetting.SetTlsClientDatabase(TlsClientDatabase.BuiltIn);

            Assert.False(await IsNamed());

            // The same connection served the three exchanges.
            Assert.Equal(1, client.ConnectionCount);
        }

        // ----- Captured ClientHello sent through a tunnel: is the tunnel decrypted? -----

        public static TheoryData<string, string, bool> TunnelDecisions => new() {
            // Filter, capture sent by the client, whether the rule applies and the tunnel is left alone.
            { "name:Firefox", "firefox", true },
            { "name:Firefox", "chrome", false },
            { "name:Chrome", "chrome", true },
            { "name:curl", "curl-openssl", true },
            { "name:curl", "curl-tls12-http11", false },
            { "ja4:t13d1517h2_8daaf6152771_3e9721a6796e", "firefox", true },
            { "ja4:t13d1517h2_8daaf6152771_3e9721a6796e", "chrome", false }
        };

        [Theory]
        [MemberData(nameof(TunnelDecisions))]
        public async Task Tunnel_Is_Left_Alone_For_The_Clients_A_Filter_Selects(
            string filter, string capture, bool leftAlone)
        {
            var clientHello = ClientHelloCapturesTests.ReadCapture(capture);

            using var listener = new TcpListener(IPAddress.Loopback, 0);

            listener.Start();

            // A remote that answers the ClientHello it receives with a fatal alert.
            var remote = Task.Run(async () => {
                using var connection = await listener.AcceptTcpClientAsync();

                var received = new byte[clientHello.Length];

                await connection.GetStream().ReadExactlyAsync(received);
                await connection.GetStream().WriteAsync(new byte[] { 0x15, 0x03, 0x03, 0x00, 0x02, 0x02, 0x28 });

                return received;
            });

            await using var proxy = StartWithoutMock(new Rule(new SkipSslTunnelingAction(), ParseFilter(filter)));

            using var client = new TcpClient { NoDelay = true };
            var tunnel = await OpenTunnel(client, proxy, $"127.0.0.1:{((IPEndPoint) listener.LocalEndpoint).Port}");

            await tunnel.WriteAsync(clientHello);

            var record = new byte[5];

            await tunnel.ReadExactlyAsync(record).AsTask().WaitAsync(Patience);

            if (leftAlone) {
                // The alert of the remote, which received the ClientHello as it was sent.
                Assert.Equal(0x15, record[0]);
                Assert.Equal(clientHello, await remote.WaitAsync(Patience));
            }
            else {
                // A handshake record: the proxy answers the ClientHello itself.
                Assert.Equal(0x16, record[0]);
                Assert.False(remote.IsCompleted);
            }
        }

        private static Filter ParseFilter(string filter)
        {
            var value = filter[(filter.IndexOf(':') + 1)..];

            return filter.StartsWith("name:", StringComparison.Ordinal)
                ? new TlsClientNameFilter(value)
                : new TlsClientFingerprintFilter(value);
        }

        /// <summary>
        ///     The JA4 this test client sends, read by a first proxy.
        /// </summary>
        private static async Task<string> Ja4OfThisClient()
        {
            await using var proxy = Start(_ => { });

            using var client = new RecordingClient(proxy, false);
            using var response = await client.Http.GetAsync(TargetUrl);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            return client.SentJa4();
        }

        private static async Task<NetworkStream> OpenTunnel(TcpClient client, RunningProxy proxy, string target)
        {
            await client.ConnectAsync(proxy.EndPoint);

            var stream = client.GetStream();

            await stream.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT {target} HTTP/1.1\r\nHost: {target}\r\n\r\n"));

            var header = new StringBuilder();
            var single = new byte[1];

            while (!header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal)) {
                Assert.Equal(1, await stream.ReadAsync(single));
                header.Append((char) single[0]);
            }

            Assert.StartsWith("HTTP/1.1 200", header.ToString());

            return stream;
        }

        /// <summary>
        ///     A proxy with the given rules, then a mocked response for every exchange.
        /// </summary>
        private static RunningProxy Start(Action<FluxzySetting> configure, params Rule[] rules)
        {
            return RunningProxy.Start(setting => {
                configure(setting);
                setting.AddAlterationRules(rules);
                setting.ConfigureRule().WhenAny().ReplyText("mocked");
            });
        }

        private static RunningProxy StartWithoutMock(params Rule[] rules)
        {
            return RunningProxy.Start(setting => setting.AddAlterationRules(rules));
        }

        private sealed class RunningProxy : IAsyncDisposable
        {
            private RunningProxy(Proxy proxy, IPEndPoint endPoint)
            {
                Proxy = proxy;
                EndPoint = endPoint;
            }

            public Proxy Proxy { get; }

            public IPEndPoint EndPoint { get; }

            public static RunningProxy Start(Action<FluxzySetting> configure)
            {
                var setting = FluxzySetting.CreateLocalRandomPort();

                setting.ClearAlterationRules();
                configure(setting);

                var proxy = new Proxy(setting,
                    new CertificateProvider(setting.CaCertificate, new InMemoryCertificateCache()),
                    new DefaultCertificateAuthorityManager());

                return new RunningProxy(proxy, proxy.Run().First());
            }

            public ValueTask DisposeAsync()
            {
                return Proxy.DisposeAsync();
            }
        }

        /// <summary>
        ///     An HttpClient through the proxy that keeps what it wrote on each connection.
        /// </summary>
        private sealed class RecordingClient : IDisposable
        {
            private readonly List<RecordingStream> _connections = new();

            public RecordingClient(RunningProxy proxy, bool http2)
            {
                var handler = new SocketsHttpHandler {
                    Proxy = new WebProxy($"http://{proxy.EndPoint}"),
                    ConnectCallback = async (_, token) => {
                        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };

                        await socket.ConnectAsync(proxy.EndPoint, token);

                        var stream = new RecordingStream(new NetworkStream(socket, true));

                        lock (_connections) {
                            _connections.Add(stream);
                        }

                        return stream;
                    }
                };

                handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;

                Http = new HttpClient(handler) {
                    DefaultRequestVersion = http2 ? HttpVersion.Version20 : HttpVersion.Version11,
                    DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
                    Timeout = Patience
                };
            }

            public HttpClient Http { get; }

            public int ConnectionCount
            {
                get
                {
                    lock (_connections) {
                        return _connections.Count;
                    }
                }
            }

            /// <summary>
            ///     The JA4 of the ClientHello written on the only connection of this client.
            /// </summary>
            public string SentJa4()
            {
                RecordingStream connection;

                lock (_connections) {
                    connection = Assert.Single(_connections);
                }

                var fingerprint = ClientHelloCapturesTests.Fingerprint(connection.ClientHello);

                Assert.NotNull(fingerprint);
                Assert.True(Ja4Syntax.IsValid(fingerprint.Ja4));

                return fingerprint.Ja4;
            }

            public void Dispose()
            {
                Http.Dispose();
            }
        }
    }
}
