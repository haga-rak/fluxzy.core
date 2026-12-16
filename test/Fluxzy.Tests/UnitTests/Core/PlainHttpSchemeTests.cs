// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Fluxzy.Core.Breakpoints;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Fluxzy.Rules.Filters.RequestFilters;
using Fluxzy.Tests._Fixtures;
using Fluxzy.Writers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Fluxzy.Tests.UnitTests.Core
{
    /// <summary>
    ///     The recorded scheme must follow the downstream transport: plain HTTP received
    ///     through a tunnel used to be recorded with an https:// url (fluxzy#517).
    /// </summary>
    public class PlainHttpSchemeTests
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

        public enum Route
        {
            Socks5,
            Connect,
            ProxyAbsoluteForm,
            ProxyOriginForm,
            ReversePlain
        }

        [Theory]
        [InlineData(Route.Socks5)]
        [InlineData(Route.Connect)]
        [InlineData(Route.ProxyAbsoluteForm)]
        [InlineData(Route.ProxyOriginForm)]
        [InlineData(Route.ReversePlain)]
        public async Task Plain_Request_Is_Recorded_As_Http_On_Every_KeepAlive_Request(Route route)
        {
            using var cts = new CancellationTokenSource(Timeout);
            await using var origin = new PlainOrigin();
            await using var proxy = new Proxy(CreateSetting(route, origin.Port));
            var exchanges = Record(proxy);

            using var client = await Open(route, proxy, origin.Port, cts.Token);

            for (var i = 0; i < 3; i++) {
                var response = await Send(client.GetStream(), route, origin.Port, $"/r{i}?q=1", cts.Token);
                Assert.StartsWith("HTTP/1.1 200", response);

                var exchange = await exchanges.ReadAsync(cts.Token);

                AssertScheme(exchange, "http", $"http://127.0.0.1:{origin.Port}/r{i}?q=1");
                Assert.False(exchange.Secure);
                Assert.Equal(origin.Port, exchange.KnownPort);
            }
        }

        [Theory]
        [InlineData(Route.Socks5, "1.1")]
        [InlineData(Route.Socks5, "2.0")]
        [InlineData(Route.Connect, "1.1")]
        public async Task Tls_Request_Is_Still_Recorded_As_Https(Route route, string httpVersion)
        {
            using var cts = new CancellationTokenSource(Timeout);
            await using var host = await InProcessHost.Create(suppressLogging: true);

            var setting = FluxzySetting.CreateLocalRandomPort();
            setting.SetServeH2(httpVersion == "2.0");
            setting.AddAlterationRules(new SkipRemoteCertificateValidationAction(), AnyFilter.Default);

            await using var proxy = new Proxy(setting);
            var exchanges = Record(proxy);
            var endPoint = proxy.Run().First();

            using var client = route == Route.Socks5
                ? Socks5ClientFactory.Create(endPoint, httpVersion: Version.Parse(httpVersion))
                : CreateProxyClient(endPoint);

            for (var i = 0; i < 2; i++) {
                var url = $"{host.BaseUrl}/hello?i={i}";
                using var response = await client.GetAsync(url, cts.Token);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);

                var exchange = await exchanges.ReadAsync(cts.Token);

                AssertScheme(exchange, "https", url);
                Assert.True(exchange.Secure);
            }
        }

        [Theory]
        [InlineData(Route.Socks5)]
        [InlineData(Route.Connect)]
        public async Task Absolute_Uri_Filter_Matches_Plain_Tunneled_Request_As_Http(Route route)
        {
            using var cts = new CancellationTokenSource(Timeout);
            await using var origin = new PlainOrigin();

            var setting = CreateSetting(route, origin.Port);
            setting.AddAlterationRules(new AddResponseHeaderAction("x-match", "http"),
                new AbsoluteUriFilter($"http://127.0.0.1:{origin.Port}/", StringSelectorOperation.StartsWith));
            setting.AddAlterationRules(new AddResponseHeaderAction("x-match", "https"),
                new AbsoluteUriFilter("https://", StringSelectorOperation.StartsWith));

            await using var proxy = new Proxy(setting);
            using var client = await Open(route, proxy, origin.Port, cts.Token);

            var response = await Send(client.GetStream(), route, origin.Port, "/filter", cts.Token);

            Assert.Contains("x-match: http\r\n", response);
            Assert.DoesNotContain("x-match: https\r\n", response);
        }

        [Theory]
        [InlineData(Route.Socks5)]
        [InlineData(Route.ProxyAbsoluteForm)]
        public async Task Plain_Request_Forwarded_To_H2_Origin_Is_Sent_As_Https(Route route)
        {
            using var cts = new CancellationTokenSource(Timeout);

            await using var host = await InProcessHost.Create(
                app => app.MapGet("/{**any}", (HttpContext c) => $"{c.Request.Protocol} {c.Request.Scheme}"),
                suppressLogging: true);

            var setting = FluxzySetting.CreateLocalRandomPort();
            setting.AddAlterationRules(new SkipRemoteCertificateValidationAction(), AnyFilter.Default);
            setting.AddAlterationRules(new ForwardAction(host.BaseUrl), AnyFilter.Default);

            await using var proxy = new Proxy(setting);
            var exchanges = Record(proxy);
            var endPoint = proxy.Run().First();

            using var client = route == Route.Socks5
                ? Socks5ClientFactory.Create(endPoint)
                : CreateProxyClient(endPoint);

            var body = await client.GetStringAsync("http://127.0.0.1:9/forwarded", cts.Token);
            Assert.Equal("HTTP/2 https", body);

            var exchange = await exchanges.ReadAsync(cts.Token);

            Assert.Equal($"{host.BaseUrl}/forwarded", exchange.FullUrl);
            Assert.True(exchange.Secure);
        }

        [Fact]
        public async Task Breakpoint_Edit_Of_Plain_Request_Keeps_Http()
        {
            using var cts = new CancellationTokenSource(Timeout);
            await using var origin = new PlainOrigin();

            var setting = CreateSetting(Route.Socks5, origin.Port);
            setting.AddAlterationRules(new BreakPointAction(), AnyFilter.Default);

            await using var proxy = new Proxy(setting);
            var exchanges = Record(proxy);

            EditRequestAtBreakpoint(proxy,
                $"GET /edited HTTP/1.1\r\nHost: 127.0.0.1:{origin.Port}\r\n\r\n");

            using var client = await Open(Route.Socks5, proxy, origin.Port, cts.Token);
            var response = await Send(client.GetStream(), Route.Socks5, origin.Port, "/original", cts.Token);

            Assert.EndsWith("/edited", response);

            AssertScheme(await exchanges.ReadAsync(cts.Token), "http",
                $"http://127.0.0.1:{origin.Port}/edited");
        }

        [Fact]
        public async Task Breakpoint_Edit_Of_Tls_Request_Keeps_Https()
        {
            using var cts = new CancellationTokenSource(Timeout);
            await using var host = await InProcessHost.Create(suppressLogging: true);

            var setting = FluxzySetting.CreateLocalRandomPort();
            setting.AddAlterationRules(new SkipRemoteCertificateValidationAction(), AnyFilter.Default);
            setting.AddAlterationRules(new BreakPointAction(), AnyFilter.Default);

            await using var proxy = new Proxy(setting);
            var exchanges = Record(proxy);

            EditRequestAtBreakpoint(proxy, $"GET /hello HTTP/1.1\r\nHost: localhost:{host.Port}\r\n\r\n");

            using var client = Socks5ClientFactory.Create(proxy.Run().First());
            using var response = await client.GetAsync($"{host.BaseUrl}/original", cts.Token);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            AssertScheme(await exchanges.ReadAsync(cts.Token), "https", $"{host.BaseUrl}/hello");
        }

        private static void AssertScheme(ExchangeInfo exchange, string scheme, string fullUrl)
        {
            Assert.Equal(fullUrl, exchange.FullUrl);
            Assert.Equal(scheme, exchange.RequestHeader.Scheme.ToString());

            var field = Assert.Single(exchange.RequestHeader.Headers,
                h => h.Name.Span.Equals(":scheme", StringComparison.Ordinal));

            Assert.Equal(scheme, field.Value.ToString());
        }

        private static void EditRequestAtBreakpoint(Proxy proxy, string header)
        {
            var edited = 0;

            proxy.ExecutionContext.BreakPointManager.OnContextUpdated += (_, args) => {
                if (Interlocked.Exchange(ref edited, 1) != 0)
                    return;

                args.Context.RequestHeaderCompletion.SetValue(new RequestSetupStepModel { FlatHeader = header });
                args.Context.ContinueUntilEnd();
            };
        }

        private static ChannelReader<ExchangeInfo> Record(Proxy proxy)
        {
            var channel = Channel.CreateUnbounded<ExchangeInfo>();

            proxy.Writer.ExchangeUpdated += (_, args) => {
                if (args.UpdateType == ArchiveUpdateType.AfterResponse)
                    channel.Writer.TryWrite(args.ExchangeInfo);
            };

            return channel.Reader;
        }

        private static FluxzySetting CreateSetting(Route route, int originPort)
        {
            var setting = FluxzySetting.CreateLocalRandomPort();

            if (route == Route.ReversePlain) {
                setting.SetReverseMode(true);
                setting.SetReverseModePlainHttp(true);
                setting.SetReverseModeForcedPort(originPort);
            }

            return setting;
        }

        private static HttpClient CreateProxyClient(IPEndPoint endPoint)
        {
            return new HttpClient(new HttpClientHandler {
                Proxy = new WebProxy($"http://{endPoint}"),
                ServerCertificateCustomValidationCallback = (_, _, _, _) => true
            });
        }

        private static async Task<TcpClient> Open(
            Route route, Proxy proxy, int originPort, CancellationToken token)
        {
            var client = new TcpClient();
            await client.ConnectAsync(proxy.Run().First(), token);

            if (route == Route.Socks5) {
                await Socks5ClientFactory.PerformSocks5HandshakeAsync(
                    client.GetStream(), new DnsEndPoint("127.0.0.1", originPort), token);
            }

            if (route == Route.Connect) {
                var stream = client.GetStream();
                var authority = $"127.0.0.1:{originPort}";

                await stream.WriteAsync(
                    Encoding.ASCII.GetBytes($"CONNECT {authority} HTTP/1.1\r\nHost: {authority}\r\n\r\n"), token);

                Assert.StartsWith("HTTP/1.1 200", await ReadMessage(stream, token));
            }

            return client;
        }

        private static async Task<string> Send(
            NetworkStream stream, Route route, int originPort, string path, CancellationToken token)
        {
            var authority = $"127.0.0.1:{originPort}";
            var target = route == Route.ProxyAbsoluteForm ? $"http://{authority}{path}" : path;

            await stream.WriteAsync(
                Encoding.ASCII.GetBytes($"GET {target} HTTP/1.1\r\nHost: {authority}\r\n\r\n"), token);

            return await ReadMessage(stream, token);
        }

        private static async Task<string> ReadMessage(Stream stream, CancellationToken token)
        {
            var buffer = new byte[16 * 1024];
            var total = 0;

            while (true) {
                var read = await stream.ReadAsync(buffer.AsMemory(total), token);

                if (read == 0)
                    throw new IOException("Connection closed before the end of the message");

                total += read;

                var text = Encoding.ASCII.GetString(buffer, 0, total);
                var headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);

                if (headerEnd < 0)
                    continue;

                var contentLength = text.Substring(0, headerEnd).Split("\r\n")
                                        .Where(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                                        .Select(l => int.Parse(l.Split(':')[1]))
                                        .FirstOrDefault();

                if (total >= headerEnd + 4 + contentLength)
                    return text;
            }
        }

        /// <summary>
        ///     Keep-alive plain HTTP origin that answers with the received request target.
        /// </summary>
        private sealed class PlainOrigin : IAsyncDisposable
        {
            private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
            private readonly CancellationTokenSource _cts = new();

            public PlainOrigin()
            {
                _listener.Start();
                Port = ((IPEndPoint) _listener.LocalEndpoint).Port;
                _ = AcceptLoop();
            }

            public int Port { get; }

            private async Task AcceptLoop()
            {
                try {
                    while (true)
                        _ = Serve(await _listener.AcceptTcpClientAsync(_cts.Token));
                }
                catch (Exception) when (_cts.IsCancellationRequested) {
                }
            }

            private async Task Serve(TcpClient client)
            {
                using (client) {
                    try {
                        var stream = client.GetStream();

                        while (true) {
                            var target = (await ReadMessage(stream, _cts.Token)).Split(' ')[1];

                            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                                $"HTTP/1.1 200 OK\r\nContent-Length: {target.Length}\r\n\r\n{target}"), _cts.Token);
                        }
                    }
                    catch (Exception e) when (e is IOException or OperationCanceledException) {
                    }
                }
            }

            public ValueTask DisposeAsync()
            {
                _cts.Cancel();
                _listener.Stop();

                return default;
            }
        }
    }
}
