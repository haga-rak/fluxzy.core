// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Fluxzy.Core.ClientHello;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Fluxzy.Tests._Fixtures
{
    /// <summary>
    ///     What the remote saw of the request: the connection it came through, and the JA3 and
    ///     the JA4 of the ClientHello that opened this connection.
    /// </summary>
    internal sealed record UpstreamSeen(string ConnectionId, string Ja3, string Protocol, string Ja4)
    {
        public string Ciphers => Ja3.Split(',')[1];
    }

    /// <summary>
    ///     A proxy in front of a local server that answers every request with an
    ///     <see cref="UpstreamSeen" />. A path that ends with "/abort" makes the server drop the
    ///     connection the request came through.
    /// </summary>
    internal sealed class UpstreamHelloSetup : IAsyncDisposable
    {
        private const string FingerprintKey = "fluxzy.test.fingerprint";

        private readonly InProcessHost _host;
        private readonly Proxy _proxy;

        private UpstreamHelloSetup(InProcessHost host, Proxy proxy, IPEndPoint proxyEndPoint, HttpClient client)
        {
            _host = host;
            _proxy = proxy;
            ProxyEndPoint = proxyEndPoint;
            Client = client;
        }

        public HttpClient Client { get; }

        public IPEndPoint ProxyEndPoint { get; }

        /// <summary>
        ///     The port of the server, which listens on localhost.
        /// </summary>
        public int HostPort => _host.Port;

        /// <summary>
        ///     The certificate of the server is self-signed. Its validation is skipped unless
        ///     <paramref name="validateRemoteCertificate" /> is set.
        /// </summary>
        public static async Task<UpstreamHelloSetup> Start(
            HttpProtocols protocols, Action<FluxzySetting> configure, bool validateRemoteCertificate = false)
        {
            var host = await StartHost(protocols);

            var setting = FluxzySetting.CreateLocalRandomPort();

            if (!validateRemoteCertificate)
                setting.AddAlterationRules(new SkipRemoteCertificateValidationAction(), AnyFilter.Default);

            configure(setting);

            var proxy = new Proxy(setting);
            var proxyEndPoint = proxy.Run().First();
            var client = Socks5ClientFactory.Create(proxyEndPoint);

            client.BaseAddress = new Uri(host.BaseUrl);

            return new UpstreamHelloSetup(host, proxy, proxyEndPoint, client);
        }

        /// <summary>
        ///     The server alone, for a client that is not the proxy.
        /// </summary>
        public static Task<InProcessHost> StartHost(HttpProtocols protocols)
        {
            return InProcessHost.Create(
                app => app.MapGet("/{**path}", (HttpContext context) => {
                    if (context.Request.Path.Value!.EndsWith("/abort", StringComparison.Ordinal)) {
                        context.Features.Get<IConnectionLifetimeFeature>()!.Abort();

                        return Results.Empty;
                    }

                    var items = context.Features.Get<IConnectionItemsFeature>()!.Items;
                    var fingerprint = (TlsClientHelloFingerprint) items[FingerprintKey]!;

                    return Results.Json(new UpstreamSeen(
                        context.Connection.Id, fingerprint.Ja3, context.Request.Protocol, fingerprint.Ja4));
                }),
                true,
                protocols,
                kestrel => kestrel.ConfigureHttpsDefaults(https =>
                    https.TlsClientHelloBytesCallback = (connection, clientHello) =>
                        connection.Items[FingerprintKey] = ReadFingerprint(clientHello.ToArray())));
        }

        public async Task<UpstreamSeen> Get(string path)
        {
            using var response = await Client.GetAsync(path);

            response.EnsureSuccessStatusCode();

            return (await response.Content.ReadFromJsonAsync<UpstreamSeen>())!;
        }

        /// <summary>
        ///     Sends a request whose outcome does not matter.
        /// </summary>
        public async Task Send(string path)
        {
            try {
                using var _ = await Client.GetAsync(path);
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
            Client.Dispose();
            await _proxy.DisposeAsync();
            await _host.DisposeAsync();
        }

        private static TlsClientHelloFingerprint ReadFingerprint(byte[] records)
        {
            if (ClientHelloFraming.Inspect(records, out var frame) != ClientHelloParseStatus.Success)
                throw new InvalidOperationException("The server did not receive a whole ClientHello");

            Span<byte> scratch = new byte[frame.HandshakeLength];

            if (!ClientHelloFraming.TryGetHandshake(records, frame, scratch, out var handshake)
                || ClientHelloParser.TryParse(handshake, out var view) != ClientHelloParseStatus.Success)
                throw new InvalidOperationException("The server received a ClientHello it cannot read");

            return TlsClientHelloFingerprint.Create(view);
        }
    }
}
