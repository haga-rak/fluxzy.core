// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Certificates;
using Fluxzy.Clients;
using Fluxzy.Core;
using Fluxzy.Core.ClientHello;
using Fluxzy.Rules;
using Xunit;

namespace Fluxzy.Tests.UnitTests.ClientHello
{
    /// <summary>
    ///     The CONNECT provider driven directly, with a bounded wait chosen by each test, to cover
    ///     the clients that do not send their ClientHello right away.
    /// </summary>
    public class TunnelClientHelloTests
    {
        // Long enough for a client that sends its ClientHello at once, even on a loaded machine.
        private static readonly TimeSpan AmpleWait = TimeSpan.FromSeconds(15);

        // For the tests where the wait has to expire.
        private static readonly TimeSpan ShortWait = TimeSpan.FromMilliseconds(150);
        private static readonly TimeSpan LongerThanTheShortWait = TimeSpan.FromMilliseconds(600);

        private sealed class Outcome
        {
            public Outcome(ExchangeSourceInitResult? result, Exchange? nextExchange, TimeSpan initDuration,
                TestContextBuilder contextBuilder)
            {
                Result = result;
                NextExchange = nextExchange;
                InitDuration = initDuration;
                ContextBuilder = contextBuilder;
            }

            public ExchangeSourceInitResult? Result { get; }

            public Exchange? NextExchange { get; }

            public TimeSpan InitDuration { get; }

            public TestContextBuilder ContextBuilder { get; }
        }

        /// <summary>
        ///     Stands for the rules: it only knows the two-argument method, and records what each
        ///     context held once the provider was done with it.
        /// </summary>
        private sealed class TestContextBuilder : IExchangeContextBuilder
        {
            private readonly bool _blindMode;
            private readonly VariableContext _variableContext = new();

            public TestContextBuilder(bool blindMode)
            {
                _blindMode = blindMode;
            }

            public List<ExchangeContext> Created { get; } = new();

            public ValueTask<ExchangeContext> Create(Authority authority, bool secure)
            {
                var context = new ExchangeContext(authority, _variableContext, null, null!) {
                    Secure = secure,
                    BlindMode = _blindMode
                };

                Created.Add(context);

                return new ValueTask<ExchangeContext>(context);
            }
        }

        private static async Task<Outcome> Run(
            ClientHelloCaptureMode captureMode, bool blindMode, bool recoverHostNameFromSni, string connectTarget,
            Func<NetworkStream, CancellationToken, Task<IDisposable?>> client, bool readNextExchange = false,
            TimeSpan? boundedWait = null)
        {
            using var certificateProvider = new CertificateProvider(Certificate.UseDefault(), new InMemoryCertificateCache());

            var contextBuilder = new TestContextBuilder(blindMode);
            var collector = new ClientHelloCollector(() => captureMode, boundedWait: boundedWait ?? AmpleWait);

            var provider = new FromProxyConnectSourceProvider(
                new SecureConnectionUpdater(certificateProvider, false), new FromIndexIdProvider(0, 0),
                NoAuthenticationMethod.Instance, contextBuilder, recoverHostNameFromSni, collector);

            using var listener = new TcpListener(IPAddress.Loopback, 0);

            listener.Start();

            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));

            var serverTask = Task.Run(async () => {
                using var connection = await listener.AcceptTcpClientAsync(cancellation.Token);
                using var buffer = Fluxzy.Misc.ResizableBuffers.RsBuffer.Allocate(1024 * 8);

                var watch = Stopwatch.StartNew();

                var result = await provider.InitClientConnection(
                    connection.GetStream(), buffer,
                    (IPEndPoint) connection.Client.LocalEndPoint!, (IPEndPoint) connection.Client.RemoteEndPoint!,
                    cancellation.Token);

                var duration = watch.Elapsed;
                Exchange? nextExchange = null;

                if (readNextExchange && result != null) {
                    using var scope = new ExchangeScope();

                    nextExchange = await result.DownStreamPipe.ReadNextExchange(buffer, scope, cancellation.Token);
                }

                return new Outcome(result, nextExchange, duration, contextBuilder);
            });

            using var tcpClient = new TcpClient { NoDelay = true };

            await tcpClient.ConnectAsync(IPAddress.Loopback, ((IPEndPoint) listener.LocalEndpoint).Port);

            var stream = tcpClient.GetStream();

            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                $"CONNECT {connectTarget} HTTP/1.1\r\nHost: {connectTarget}\r\n\r\n"), cancellation.Token);

            var accepted = new byte[ProxyConstants.AcceptTunnelResponseString.Length];

            await stream.ReadExactlyAsync(accepted, cancellation.Token);

            var keepAlive = await client(stream, cancellation.Token);

            try {
                return await serverTask;
            }
            finally {
                keepAlive?.Dispose();
            }
        }

        private static Func<NetworkStream, CancellationToken, Task<IDisposable?>> TlsClient(
            string host, TimeSpan delay, bool sendRequest = false)
        {
            return async (stream, token) => {
                await Task.Delay(delay, token);

                var ssl = new SslStream(stream, false, (_, _, _, _) => true);

                await ssl.AuthenticateAsClientAsync(host);

                if (sendRequest) {
                    await ssl.WriteAsync(Encoding.ASCII.GetBytes($"GET / HTTP/1.1\r\nHost: {host}\r\n\r\n"), token);
                    await ssl.FlushAsync(token);
                }

                return ssl;
            };
        }

        private static readonly Func<NetworkStream, CancellationToken, Task<IDisposable?>> SilentClient =
            (_, _) => Task.FromResult<IDisposable?>(null);

        [Fact]
        public async Task Nothing_Is_Read_When_Nobody_Needs_It()
        {
            var outcome = await Run(ClientHelloCaptureMode.None, false, false, "example.com:443",
                TlsClient("example.com", TimeSpan.Zero));

            Assert.NotNull(outcome.Result);
            Assert.True(outcome.Result.ProvisionalExchange.Authority.Secure);
            Assert.Null(outcome.Result.ProvisionalExchange.Context.ClientHello);
        }

        [Fact]
        public async Task Fingerprint_Read_In_The_Handshake_Reaches_The_Tunnel_And_Its_Exchanges()
        {
            var outcome = await Run(ClientHelloCaptureMode.InHandshake, false, false, "example.com:443",
                TlsClient("example.com", TimeSpan.Zero, true), true);

            Assert.NotNull(outcome.Result);
            Assert.NotNull(outcome.NextExchange);

            var fingerprint = outcome.Result.ProvisionalExchange.Context.ClientHello;

            Assert.NotNull(fingerprint);
            Assert.True(fingerprint.HasExtension(TlsExtensionTypes.ServerName));
            Assert.Same(fingerprint, outcome.NextExchange.Context.ClientHello);
        }

        [Fact]
        public async Task Fingerprint_Read_Before_The_Authority_Rules_Reaches_The_Tunnel_And_Its_Exchanges()
        {
            var outcome = await Run(ClientHelloCaptureMode.BeforeAuthorityRules, false, false, "example.com:443",
                TlsClient("example.com", TimeSpan.Zero, true), true);

            Assert.NotNull(outcome.Result);
            Assert.NotNull(outcome.NextExchange);

            var fingerprint = outcome.Result.ProvisionalExchange.Context.ClientHello;

            Assert.NotNull(fingerprint);
            Assert.Same(fingerprint, outcome.NextExchange.Context.ClientHello);
        }

        [Fact]
        public async Task Client_Slower_Than_The_Bounded_Wait_Still_Completes_Its_Handshake_And_Is_Fingerprinted()
        {
            // The early read gives up, the tunnel context is created without fingerprint, then
            // the handshake waits for the client as it always did.
            var outcome = await Run(ClientHelloCaptureMode.BeforeAuthorityRules, false, false, "example.com:443",
                TlsClient("example.com", LongerThanTheShortWait, true), true, ShortWait);

            Assert.NotNull(outcome.Result);
            Assert.NotNull(outcome.NextExchange);
            Assert.True(outcome.Result.ProvisionalExchange.Authority.Secure);

            var fingerprint = outcome.Result.ProvisionalExchange.Context.ClientHello;

            Assert.NotNull(fingerprint);
            Assert.Same(fingerprint, outcome.NextExchange.Context.ClientHello);
        }

        [Fact]
        public async Task Client_Slower_Than_The_Bounded_Wait_Keeps_Its_Ip_Authority_When_The_Name_Is_To_Be_Recovered()
        {
            var outcome = await Run(ClientHelloCaptureMode.None, false, true, "203.0.113.5:443",
                TlsClient("example.com", LongerThanTheShortWait, true), true, ShortWait);

            Assert.NotNull(outcome.Result);
            Assert.NotNull(outcome.NextExchange);

            var exchange = outcome.Result.ProvisionalExchange;

            Assert.Equal("203.0.113.5", exchange.Authority.HostName);
            Assert.True(exchange.Authority.Secure);
            Assert.Null(exchange.Context.RemoteHostIp);
            Assert.Null(exchange.Context.ClientHello);
        }

        [Fact]
        public async Task Recovered_Name_And_Fingerprint_Come_From_A_Single_Read()
        {
            var outcome = await Run(ClientHelloCaptureMode.InHandshake, false, true, "203.0.113.5:443",
                TlsClient("example.com", TimeSpan.Zero, true), true);

            Assert.NotNull(outcome.Result);
            Assert.NotNull(outcome.NextExchange);

            var exchange = outcome.Result.ProvisionalExchange;

            Assert.Equal("example.com", exchange.Authority.HostName);
            Assert.Equal(IPAddress.Parse("203.0.113.5"), exchange.Context.RemoteHostIp);
            Assert.NotNull(exchange.Context.ClientHello);

            Assert.Equal(IPAddress.Parse("203.0.113.5"), outcome.NextExchange.Context.RemoteHostIp);
            Assert.Same(exchange.Context.ClientHello, outcome.NextExchange.Context.ClientHello);
        }

        [Fact]
        public async Task Silent_Client_Of_A_Blind_Tunnel_Is_Not_Delayed_When_The_Fingerprint_Is_Read_In_The_Handshake()
        {
            var outcome = await Run(ClientHelloCaptureMode.InHandshake, true, false, "example.com:25", SilentClient);

            // Nothing waits for the client: the tunnel opens long before the bounded wait.
            Assert.NotNull(outcome.Result);
            Assert.True(outcome.InitDuration < AmpleWait / 3, $"The tunnel took {outcome.InitDuration} to open");
            Assert.Null(outcome.Result.ProvisionalExchange.Context.ClientHello);
        }

        [Fact]
        public async Task Silent_Client_Of_A_Blind_Tunnel_Is_Released_After_The_Bounded_Wait_When_Read_Before_The_Rules()
        {
            var outcome = await Run(ClientHelloCaptureMode.BeforeAuthorityRules, true, false, "example.com:25",
                SilentClient, boundedWait: ShortWait);

            Assert.NotNull(outcome.Result);
            Assert.InRange(outcome.InitDuration, ShortWait - TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(10));
            Assert.Null(outcome.Result.ProvisionalExchange.Context.ClientHello);
        }

        [Fact]
        public async Task Blind_Tunnel_Read_Before_The_Rules_Carries_The_Fingerprint_On_Its_Context()
        {
            var clientHello = ClientHelloCapturesTests.ReadCapture("firefox");

            var outcome = await Run(ClientHelloCaptureMode.BeforeAuthorityRules, true, false, "example.com:443",
                async (stream, token) => {
                    await stream.WriteAsync(clientHello, token);

                    return null;
                });

            Assert.NotNull(outcome.Result);

            var fingerprint = outcome.Result.ProvisionalExchange.Context.ClientHello;

            Assert.NotNull(fingerprint);
            Assert.Equal("t13d1517h2_8daaf6152771_3e9721a6796e", fingerprint.Ja4);
        }
    }
}
