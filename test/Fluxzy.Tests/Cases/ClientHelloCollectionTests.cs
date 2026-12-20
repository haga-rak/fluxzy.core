// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;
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
    ///     Collection of the ClientHello fingerprint through a running proxy, with a real TLS
    ///     client. Responses are mocked, so no remote server is involved.
    ///     The fingerprint found by the rules is compared with the one of the bytes the client
    ///     wrote on its socket.
    /// </summary>
    public class ClientHelloCollectionTests
    {
        private const string TargetUrl = "https://client-hello.fluxzy.test/";

        public enum Access
        {
            HttpProxy,
            Socks5,
            Reverse
        }

        private const ClientHelloCaptureMode None = ClientHelloCaptureMode.None;
        private const ClientHelloCaptureMode InHandshake = ClientHelloCaptureMode.InHandshake;
        private const ClientHelloCaptureMode BeforeAuthorityRules = ClientHelloCaptureMode.BeforeAuthorityRules;

        private sealed class RunningProxy : IAsyncDisposable
        {
            private RunningProxy(Proxy proxy, IPEndPoint endPoint)
            {
                Proxy = proxy;
                EndPoint = endPoint;
            }

            public Proxy Proxy { get; }

            public IPEndPoint EndPoint { get; }

            public static RunningProxy Start(Access access, bool serveH2, params Rule[] rules)
            {
                return Start(access, serveH2, true, rules);
            }

            /// <summary>
            ///     A forward proxy whose only rules are the given ones: nothing is mocked.
            /// </summary>
            public static RunningProxy StartWithoutMock(params Rule[] rules)
            {
                return Start(Access.HttpProxy, false, false, rules);
            }

            private static RunningProxy Start(Access access, bool serveH2, bool mockResponses, Rule[] rules)
            {
                var setting = FluxzySetting.CreateLocalRandomPort();

                setting.SetServeH2(serveH2);

                if (access == Access.Reverse)
                    setting.SetReverseMode(true);

                if (mockResponses) {
                    ConfigureRules(setting, rules);
                }
                else {
                    setting.ClearAlterationRules();
                    setting.AddAlterationRules(rules);
                }

                var proxy = new Proxy(setting,
                    new CertificateProvider(setting.CaCertificate, new InMemoryCertificateCache()),
                    new DefaultCertificateAuthorityManager());

                return new RunningProxy(proxy, proxy.Run().First());
            }

            /// <summary>
            ///     The given rules, then a mocked response for everything.
            /// </summary>
            public static void ConfigureRules(FluxzySetting setting, params Rule[] rules)
            {
                setting.ClearAlterationRules();
                setting.AddAlterationRules(rules);
                setting.ConfigureRule().WhenAny().ReplyText("mocked");
            }

            public ValueTask DisposeAsync()
            {
                return Proxy.DisposeAsync();
            }
        }

        private sealed class TestClient : IDisposable
        {
            private readonly List<RecordingStream> _connections = new();

            public TestClient(
                RunningProxy proxy, Access access, bool http2,
                Func<Stream, byte[], CancellationToken, Task>? sendClientHello = null,
                SslProtocols protocols = SslProtocols.None)
            {
                var handler = new SocketsHttpHandler {
                    UseProxy = access != Access.Reverse,
                    Proxy = access switch {
                        Access.HttpProxy => new WebProxy($"http://{proxy.EndPoint}"),
                        Access.Socks5 => new WebProxy($"socks5://{proxy.EndPoint}"),
                        _ => null
                    },

                    // Every connection goes to the proxy: through it, or straight to it in reverse mode.
                    ConnectCallback = async (_, token) => {
                        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };

                        await socket.ConnectAsync(proxy.EndPoint, token);

                        var stream = new RecordingStream(new NetworkStream(socket, true), sendClientHello);

                        lock (_connections) {
                            _connections.Add(stream);
                        }

                        return stream;
                    }
                };

                handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
                handler.SslOptions.EnabledSslProtocols = protocols;

                Http = new HttpClient(handler) {
                    DefaultRequestVersion = http2 ? HttpVersion.Version20 : HttpVersion.Version11,
                    DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
                    Timeout = TimeSpan.FromSeconds(20)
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
            ///     The fingerprint of the ClientHello this client wrote on its only connection.
            /// </summary>
            public TlsClientHelloFingerprint SentFingerprint()
            {
                RecordingStream connection;

                lock (_connections) {
                    connection = Assert.Single(_connections);
                }

                var clientHello = connection.ClientHello;

                Assert.NotNull(clientHello);

                var fingerprint = ClientHelloCapturesTests.Fingerprint(clientHello);

                Assert.NotNull(fingerprint);

                return fingerprint;
            }

            public async Task<Version> GetAsync(string url = TargetUrl)
            {
                using var response = await Http.GetAsync(url);

                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal("mocked", await response.Content.ReadAsStringAsync());

                return response.Version;
            }

            public void Dispose()
            {
                Http.Dispose();
            }
        }

        public static TheoryData<Access, bool> AccessAndProtocols => new() {
            { Access.HttpProxy, false },
            { Access.HttpProxy, true },
            { Access.Socks5, false },
            { Access.Socks5, true },
            { Access.Reverse, false },
            { Access.Reverse, true }
        };

        [Theory]
        [MemberData(nameof(AccessAndProtocols))]
        public async Task Every_Exchange_Of_A_Connection_Gets_The_Fingerprint_Of_What_The_Client_Sent(
            Access access, bool http2)
        {
            var probe = new ClientHelloProbeAction(InHandshake);

            await using var proxy = RunningProxy.Start(access, http2, new Rule(probe, AnyFilter.Default));
            using var client = new TestClient(proxy, access, http2);

            for (var i = 0; i < 3; i++) {
                Assert.Equal(http2 ? HttpVersion.Version20 : HttpVersion.Version11, await client.GetAsync());
            }

            var sent = client.SentFingerprint();
            var seen = probe.Seen.ToArray();

            Assert.Equal(3, seen.Length);
            Assert.All(seen, Assert.NotNull);
            Assert.All(seen, fingerprint => Assert.Same(seen[0], fingerprint));

            Assert.Equal(sent.Ja3, seen[0]!.Ja3);
            Assert.Equal(sent.Ja4, seen[0]!.Ja4);
            Assert.Equal(sent.AlpnProtocols, seen[0]!.AlpnProtocols);

            // The .NET client announces h2 when asked for it, and no protocol at all otherwise.
            Assert.Equal(http2 ? new[] { "h2" } : Array.Empty<string>(), seen[0]!.AlpnProtocols);
            Assert.False(seen[0]!.ExtensionOrderVaries);
        }

        [Theory]
        [MemberData(nameof(AccessAndProtocols))]
        public async Task Connections_Of_The_Same_Client_Share_One_Fingerprint_Instance(Access access, bool http2)
        {
            var probe = new ClientHelloProbeAction(InHandshake);

            await using var proxy = RunningProxy.Start(access, http2, new Rule(probe, AnyFilter.Default));

            for (var i = 0; i < 3; i++) {
                using var client = new TestClient(proxy, access, http2);

                await client.GetAsync($"https://host-{i}.fluxzy.test/");
            }

            var seen = probe.Seen.ToArray();

            Assert.Equal(3, seen.Length);
            Assert.NotNull(seen[0]);
            Assert.All(seen, fingerprint => Assert.Same(seen[0], fingerprint));
        }

        [Theory]
        [MemberData(nameof(AccessAndProtocols))]
        public async Task Nothing_Is_Collected_When_No_Rule_Needs_It(Access access, bool http2)
        {
            var probe = new ClientHelloProbeAction(None);

            await using var proxy = RunningProxy.Start(access, http2, new Rule(probe, AnyFilter.Default));
            using var client = new TestClient(proxy, access, http2);

            await client.GetAsync();
            await client.GetAsync();

            Assert.Equal(new TlsClientHelloFingerprint?[] { null, null }, probe.Seen);
        }

        [Theory]
        [InlineData(Access.HttpProxy)]
        [InlineData(Access.Socks5)]
        public async Task Authority_Rules_Of_A_Tunnel_See_The_Fingerprint_Only_When_Read_Before_Them(Access access)
        {
            var inHandshake = new ClientHelloProbeAction(InHandshake, FilterScope.OnAuthorityReceived);
            var before = new ClientHelloProbeAction(BeforeAuthorityRules, FilterScope.OnAuthorityReceived);

            await using (var proxy = RunningProxy.Start(access, false, new Rule(inHandshake, AnyFilter.Default))) {
                using var client = new TestClient(proxy, access, false);

                await client.GetAsync();
                await client.GetAsync();
            }

            await using (var proxy = RunningProxy.Start(access, false, new Rule(before, AnyFilter.Default))) {
                using var client = new TestClient(proxy, access, false);

                await client.GetAsync();
                await client.GetAsync();

                Assert.Equal(client.SentFingerprint().Ja3, before.Seen.First()!.Ja3);
            }

            // The first context is the one of the tunnel, created before the handshake.
            Assert.Null(inHandshake.Seen.First());
            Assert.All(inHandshake.Seen.Skip(1), Assert.NotNull);
            Assert.True(inHandshake.Seen.Count >= 3);

            Assert.All(before.Seen, Assert.NotNull);
            Assert.True(before.Seen.Count >= 3);
        }

        [Theory]
        [InlineData((int) InHandshake)]
        [InlineData((int) BeforeAuthorityRules)]
        public async Task Authority_Rules_In_Reverse_Mode_Always_See_The_Fingerprint(int capture)
        {
            var probe = new ClientHelloProbeAction((ClientHelloCaptureMode) capture, FilterScope.OnAuthorityReceived);

            await using var proxy = RunningProxy.Start(Access.Reverse, false, new Rule(probe, AnyFilter.Default));
            using var client = new TestClient(proxy, Access.Reverse, false);

            await client.GetAsync();
            await client.GetAsync();

            Assert.True(probe.Seen.Count >= 2);
            Assert.All(probe.Seen, Assert.NotNull);
            Assert.Equal(client.SentFingerprint().Ja3, probe.Seen.First()!.Ja3);
        }

        [Theory]
        [InlineData(Access.HttpProxy)]
        [InlineData(Access.Reverse)]
        public async Task Collection_Follows_The_Rules_Updated_At_Runtime(Access access)
        {
            var silent = new ClientHelloProbeAction(None);
            var consumer = new ClientHelloProbeAction(InHandshake);

            await using var proxy = RunningProxy.Start(access, false, new Rule(silent, AnyFilter.Default));

            async Task Request()
            {
                using var client = new TestClient(proxy, access, false);

                await client.GetAsync();
            }

            await Request();

            proxy.Proxy.UpdateRules(setting => RunningProxy.ConfigureRules(setting,
                new Rule(silent, AnyFilter.Default), new Rule(consumer, AnyFilter.Default)));

            await Request();

            proxy.Proxy.UpdateRules(setting => RunningProxy.ConfigureRules(setting, new Rule(silent, AnyFilter.Default)));

            await Request();

            Assert.Equal(3, silent.Seen.Count);
            Assert.Null(silent.Seen.ElementAt(0));
            Assert.NotNull(silent.Seen.ElementAt(1));
            Assert.Null(silent.Seen.ElementAt(2));
            Assert.NotNull(Assert.Single(consumer.Seen));
        }

        [Theory]
        [MemberData(nameof(AccessAndProtocols))]
        public async Task ClientHello_Split_Over_Two_Records_Is_Collected_And_The_Handshake_Succeeds(
            Access access, bool http2)
        {
            var probe = new ClientHelloProbeAction(BeforeAuthorityRules);

            await using var proxy = RunningProxy.Start(access, http2, new Rule(probe, AnyFilter.Default));

            // Re-frame the single record of the client into two records, cut inside the message.
            using var client = new TestClient(proxy, access, http2, async (server, clientHello, token) => {
                var handshake = clientHello.AsSpan(ClientHelloFraming.RecordHeaderLength).ToArray();
                var split = ClientHelloBytes.Records(handshake, handshake.Length / 3);

                Assert.Equal(clientHello.Length + ClientHelloFraming.RecordHeaderLength, split.Length);

                await server.WriteAsync(split, token);
            });

            await client.GetAsync();
            await client.GetAsync();

            Assert.Equal(2, probe.Seen.Count);
            Assert.All(probe.Seen, Assert.NotNull);
            Assert.Equal(client.SentFingerprint().Ja3, probe.Seen.First()!.Ja3);
        }

        [Theory]
        [MemberData(nameof(AccessAndProtocols))]
        public async Task ClientHello_Arriving_In_Several_Segments_Is_Collected_And_The_Handshake_Succeeds(
            Access access, bool http2)
        {
            var probe = new ClientHelloProbeAction(BeforeAuthorityRules);

            await using var proxy = RunningProxy.Start(access, http2, new Rule(probe, AnyFilter.Default));

            // One byte, then the rest of the record header, then the message in two parts.
            using var client = new TestClient(proxy, access, http2, async (server, clientHello, token) => {
                var cuts = new[] { 0, 1, 5, clientHello.Length / 2, clientHello.Length };

                for (var i = 0; i < cuts.Length - 1; i++) {
                    await server.WriteAsync(clientHello.AsMemory(cuts[i], cuts[i + 1] - cuts[i]), token);
                    await server.FlushAsync(token);
                    await Task.Delay(40, token);
                }
            });

            await client.GetAsync();

            Assert.NotNull(Assert.Single(probe.Seen));
            Assert.Equal(client.SentFingerprint().Ja3, probe.Seen.First()!.Ja3);
        }

        [Theory]
        [InlineData(Access.HttpProxy)]
        [InlineData(Access.Reverse)]
        public async Task Tls12_Client_Is_Reported_As_Such(Access access)
        {
            var probe = new ClientHelloProbeAction(InHandshake);

            await using var proxy = RunningProxy.Start(access, false, new Rule(probe, AnyFilter.Default));
            using var client = new TestClient(proxy, access, false, protocols: SslProtocols.Tls12);

            await client.GetAsync();

            var fingerprint = Assert.Single(probe.Seen);

            Assert.NotNull(fingerprint);
            Assert.StartsWith("t12d", fingerprint.Ja4);
            Assert.Equal(client.SentFingerprint().Ja4, fingerprint.Ja4);
        }

        // ----- Tunnels that fluxzy does not terminate -----

        private static async Task<NetworkStream> OpenTunnel(RunningProxy proxy, string target)
        {
            var client = new TcpClient { NoDelay = true };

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

        [Fact]
        public async Task Blind_Tunnel_Is_Not_Touched_When_The_Fingerprint_Is_Read_In_The_Handshake()
        {
            // A server that talks first, as SMTP does: a proxy waiting for a ClientHello before
            // opening the tunnel would leave both sides waiting for each other.
            using var listener = new TcpListener(IPAddress.Loopback, 0);

            listener.Start();

            var serverTask = Task.Run(async () => {
                using var connection = await listener.AcceptTcpClientAsync();

                await connection.GetStream().WriteAsync(Encoding.ASCII.GetBytes("220 ready\r\n"));

                var buffer = new byte[64];
                var read = await connection.GetStream().ReadAsync(buffer);

                return Encoding.ASCII.GetString(buffer, 0, read);
            });

            await using var proxy = RunningProxy.StartWithoutMock(
                new Rule(new ClientHelloProbeAction(InHandshake), AnyFilter.Default),
                new Rule(new SkipSslTunnelingAction(), AnyFilter.Default));

            var watch = System.Diagnostics.Stopwatch.StartNew();

            await using var tunnel = await OpenTunnel(proxy, $"127.0.0.1:{((IPEndPoint) listener.LocalEndpoint).Port}");

            var banner = new byte[11];

            await tunnel.ReadExactlyAsync(banner).AsTask().WaitAsync(TimeSpan.FromSeconds(20));

            Assert.Equal("220 ready\r\n", Encoding.ASCII.GetString(banner));
            Assert.True(watch.Elapsed < ClientHelloCollector.DefaultBoundedWait - TimeSpan.FromSeconds(1),
                $"The banner took {watch.Elapsed}");

            await tunnel.WriteAsync(Encoding.ASCII.GetBytes("EHLO test\r\n"));

            Assert.Equal("EHLO test\r\n", await serverTask.WaitAsync(TimeSpan.FromSeconds(20)));
        }

        [Theory]
        [InlineData((int) InHandshake)]
        [InlineData((int) BeforeAuthorityRules)]
        public async Task Blind_Tunnel_Delivers_The_ClientHello_Unchanged(int capture)
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);

            listener.Start();

            var clientHello = ClientHelloCapturesTests.ReadCapture("firefox");

            var serverTask = Task.Run(async () => {
                using var connection = await listener.AcceptTcpClientAsync();

                var received = new byte[clientHello.Length];

                await connection.GetStream().ReadExactlyAsync(received);
                await connection.GetStream().WriteAsync(new byte[] { 0x15, 0x03, 0x03, 0x00, 0x02, 0x02, 0x28 });

                return received;
            });

            await using var proxy = RunningProxy.StartWithoutMock(
                new Rule(new ClientHelloProbeAction((ClientHelloCaptureMode) capture), AnyFilter.Default),
                new Rule(new SkipSslTunnelingAction(), AnyFilter.Default));

            await using var tunnel = await OpenTunnel(proxy, $"127.0.0.1:{((IPEndPoint) listener.LocalEndpoint).Port}");

            await tunnel.WriteAsync(clientHello);

            var alert = new byte[7];

            await tunnel.ReadExactlyAsync(alert).AsTask().WaitAsync(TimeSpan.FromSeconds(20));

            Assert.Equal(clientHello, await serverTask.WaitAsync(TimeSpan.FromSeconds(20)));
            Assert.Equal(0x15, alert[0]);
        }

        [Theory]
        [InlineData((int) InHandshake)]
        [InlineData((int) BeforeAuthorityRules)]
        public async Task Plain_Http_Inside_A_Tunnel_Still_Works(int capture)
        {
            var probe = new ClientHelloProbeAction((ClientHelloCaptureMode) capture);

            await using var proxy = RunningProxy.Start(Access.HttpProxy, false, new Rule(probe, AnyFilter.Default));
            await using var tunnel = await OpenTunnel(proxy, "plain.fluxzy.test:80");

            await tunnel.WriteAsync(Encoding.ASCII.GetBytes(
                "GET /hello HTTP/1.1\r\nHost: plain.fluxzy.test\r\nConnection: close\r\n\r\n"));

            using var reader = new StreamReader(tunnel, Encoding.ASCII);

            var response = await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(20));

            Assert.StartsWith("HTTP/1.1 200", response);
            Assert.EndsWith("mocked", response);
            Assert.Null(Assert.Single(probe.Seen));
        }
    }
}
