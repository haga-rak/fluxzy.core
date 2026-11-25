// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Clients.H11;
using Fluxzy.Readers;
using Fluxzy.Rules.Actions;
using Fluxzy.Tests._Fixtures;
using Xunit;

namespace Fluxzy.Tests.UnitTests.Websockets
{
    /// <summary>
    ///     Messages going both ways at the same time, through the proxy and a local echo server.
    ///     Each direction updates the same exchange in the archive: two updates used to collide
    ///     on the exchange file, which ended the capture of one direction and then held the
    ///     websocket itself once 64 KB were waiting to be captured.
    /// </summary>
    public class WebSocketDuplexCaptureTests : IAsyncDisposable
    {
        private readonly string _archiveDirectory;
        private readonly CancellationTokenSource _cts;

        public WebSocketDuplexCaptureTests()
        {
            _archiveDirectory = Path.Combine(
                Path.GetTempPath(), "fluxzy-ws-duplex", Guid.NewGuid().ToString("N"));
            _cts = new CancellationTokenSource(TimeSpan.FromSeconds(TimeoutConstants.Extended));
        }

        public ValueTask DisposeAsync()
        {
            _cts.Dispose();

            try {
                if (Directory.Exists(_archiveDirectory))
                    Directory.Delete(_archiveDirectory, true);
            }
            catch {
                // best effort cleanup
            }

            return default;
        }

        [Fact]
        public async Task Messages_Sent_While_Receiving_Are_All_Forwarded_And_Captured()
        {
            // 300 KB each way, well above what a stopped capture lets through
            const int messageCount = 300;
            var payload = new byte[1024];

            new Random(9).NextBytes(payload);

            await using var host = await InProcessHost.Create(
                WebSocketFramingTests.ConfigureEchoWebSocket, suppressLogging: true);

            var setting = FluxzySetting
                          .CreateLocalRandomPort()
                          .SetOutDirectory(_archiveDirectory);

            setting.ConfigureRule()
                   .WhenAny()
                   .Do(new SkipRemoteCertificateValidationAction());

            await using (var proxy = new Proxy(setting)) {
                var endpoint = proxy.Run().First();

                using var ws = new ClientWebSocket();
                ws.Options.Proxy = new WebProxy($"http://{endpoint.Address}:{endpoint.Port}");

                await ws.ConnectAsync(new Uri($"wss://localhost:{host.Port}/ws"), _cts.Token);

                var receiving = ReceiveMessages(ws, messageCount);

                for (var i = 0; i < messageCount; i++) {
                    await ws.SendAsync(payload, WebSocketMessageType.Binary,
                        WebSocketMessageFlags.EndOfMessage | WebSocketMessageFlags.DisableCompression,
                        _cts.Token);
                }

                Assert.Equal(messageCount, await receiving);

                await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", _cts.Token);
            }

            using var reader = new DirectoryArchiveReader(_archiveDirectory);
            var exchange = reader.ReadAllExchanges().Single();

            Assert.NotNull(exchange.WebSocketMessages);

            // Close frames are messages too, only data messages are counted
            var dataMessages = exchange.WebSocketMessages!.Where(m => (int) m.OpCode < 8).ToList();

            Assert.Equal(messageCount, dataMessages.Count(m => m.Direction == WsMessageDirection.Sent));
            Assert.Equal(messageCount, dataMessages.Count(m => m.Direction == WsMessageDirection.Receive));
            Assert.All(dataMessages, m => Assert.Equal(payload.Length, m.WrittenLength));
        }

        private async Task<int> ReceiveMessages(ClientWebSocket ws, int expected)
        {
            var buffer = new byte[16 * 1024];
            var received = 0;

            while (received < expected) {
                var result = await ws.ReceiveAsync(buffer, _cts.Token);

                if (result.MessageType == WebSocketMessageType.Close)
                    break;

                if (result.EndOfMessage)
                    received++;
            }

            return received;
        }
    }
}
