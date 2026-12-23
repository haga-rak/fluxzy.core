// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Clients.H2;
using Fluxzy.Core;
using Fluxzy.Core.ClientHello;

namespace Fluxzy.Cli.Commands.TlsClients
{
    /// <summary>
    /// A client that connected to a <see cref="TlsClientListener" />
    /// </summary>
    internal sealed class ListenedClient
    {
        public ListenedClient(
            TlsClientHelloFingerprint fingerprint, string? serverName, string? userAgent,
            H2Fingerprint? h2Fingerprint = null, bool sentRequest = false)
        {
            Fingerprint = fingerprint;
            ServerName = serverName;
            UserAgent = userAgent;
            H2Fingerprint = h2Fingerprint;
            SentRequest = sentRequest;
        }

        public TlsClientHelloFingerprint Fingerprint { get; }

        public string? ServerName { get; }

        /// <summary>
        /// Null when the client sent no request: it gave up in the handshake, typically because
        /// it does not trust the certificate, or it sent no User-Agent header
        /// </summary>
        public string? UserAgent { get; }

        /// <summary>
        /// What the client opened its HTTP/2 connection with, up to its first request. Null
        /// when the client did not pick HTTP/2, or sent no request over it
        /// </summary>
        public H2Fingerprint? H2Fingerprint { get; }

        /// <summary>
        /// False for a connection that ended before a request was read: the client gave up in
        /// the handshake, or opened a connection it did not use
        /// </summary>
        public bool SentRequest { get; }

        /// <summary>
        /// True when the ClientHello offers to resume a TLS session. It then holds an extension
        /// that the client does not send on a first connection (pre_shared_key), and its JA4
        /// is another one
        /// </summary>
        public bool ResumesSession => Fingerprint.HasExtension(TlsExtensionTypes.PreSharedKey);
    }

    /// <summary>
    /// Answers TLS connections to tell which ClientHello opened them. The ClientHello is read
    /// with the reader of the proxy, so a fingerprint is the one a proxy gives to the same
    /// client. The handshake is then completed with a certificate of the fluxzy authority and
    /// the client gets its fingerprint as a text page. A client is reported whether or not it
    /// goes that far. A client that offers HTTP/2 is answered over HTTP/2, and its first frames
    /// are read the same way: with the reader of the proxy.
    /// </summary>
    internal sealed class TlsClientListener : IAsyncDisposable
    {
        private static readonly TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(10);

        // What a client is given to close a connection once it is answered
        private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(2);

        // HTTP/2 first: it is picked for a client that offers both, which shows its HTTP/2 fingerprint
        private static readonly List<SslApplicationProtocol> Protocols = new() {
            SslApplicationProtocol.Http2, SslApplicationProtocol.Http11
        };

        private const int MaxRequestHeaderLength = 16 * 1024;

        private readonly ClientHelloReader _reader = new(new ClientHelloFingerprintCache());
        private readonly ICertificateProvider _certificateProvider;
        private readonly Func<ListenedClient, string> _page;
        private readonly Action<ListenedClient> _onClient;
        private readonly CancellationTokenSource _stopSource = new();
        private readonly List<TcpListener> _listeners = new();
        private readonly List<Task> _acceptLoops = new();

        private int _pending;

        /// <param name="certificateProvider"></param>
        /// <param name="page">The text a client gets when it sends a request</param>
        /// <param name="onClient">Called once for each connection that starts with a ClientHello</param>
        public TlsClientListener(
            ICertificateProvider certificateProvider, Func<ListenedClient, string> page,
            Action<ListenedClient> onClient)
        {
            _certificateProvider = certificateProvider;
            _page = page;
            _onClient = onClient;
        }

        /// <summary>
        /// Starts to accept connections and returns the end points bound, with the port the OS
        /// assigned when 0 was asked.
        /// </summary>
        public IReadOnlyList<IPEndPoint> Start(IEnumerable<IPEndPoint> endPoints)
        {
            var result = new List<IPEndPoint>();

            foreach (var endPoint in endPoints) {
                var listener = new TcpListener(endPoint);

                listener.Start();

                _listeners.Add(listener);
                _acceptLoops.Add(Task.Run(() => Accept(listener)));

                result.Add((IPEndPoint) listener.LocalEndpoint);
            }

            return result;
        }

        private async Task Accept(TcpListener listener)
        {
            var token = _stopSource.Token;

            try {
                while (true) {
                    var client = await listener.AcceptTcpClientAsync(token);

                    Interlocked.Increment(ref _pending);

                    _ = Task.Run(() => Serve(client, token), CancellationToken.None);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException
                                           or ObjectDisposedException) {
                // Stopped
            }
        }

        private async Task Serve(TcpClient client, CancellationToken stopToken)
        {
            try {
                using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(stopToken);

                timeoutSource.CancelAfter(ConnectionTimeout);

                using (client) {
                    await Serve(client.GetStream(), timeoutSource.Token);
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException
                                           or ObjectDisposedException) {
                // The client is gone, or said nothing
            }
            finally {
                Interlocked.Decrement(ref _pending);
            }
        }

        private async Task Serve(Stream stream, CancellationToken token)
        {
            var clientHello = await _reader.ReadAsync(
                stream, ClientHelloParts.Fingerprint | ClientHelloParts.ServerName, null, token);

            await using var prefixedStream = clientHello.Stream;

            if (clientHello.Fingerprint == null) {
                // Not a TLS client
                return;
            }

            var request = new Request();
            var reported = false;

            void Report()
            {
                if (reported) {
                    return;
                }

                reported = true;

                _onClient(ToClient(clientHello, request));
            }

            try {
                await Answer(clientHello, request, Report, token);
            }
            catch (Exception ex) when (ex is IOException or AuthenticationException or SocketException
                                           or OperationCanceledException or ObjectDisposedException) {
                // What was read up to there is what is reported: the ClientHello at least
            }

            Report();
        }

        private static ListenedClient ToClient(ClientHelloReadResult clientHello, Request request)
        {
            return new ListenedClient(
                clientHello.Fingerprint!, clientHello.ServerName, request.UserAgent, request.H2Fingerprint,
                request.Read);
        }

        /// <summary>
        /// Completes the handshake, reads the request and answers it. What the request tells of
        /// the client is left in <paramref name="request" /> as soon as it is read, for a client
        /// that does not wait for the answer. <paramref name="answered" /> is called once the
        /// answer is sent, before the client is given the time to close the connection.
        /// </summary>
        private async Task Answer(
            ClientHelloReadResult clientHello, Request request, Action answered, CancellationToken token)
        {
            await using var secureStream = new SslStream(clientHello.Stream, true);

            await secureStream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions {
                ApplicationProtocols = Protocols,
                ClientCertificateRequired = false,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                EncryptionPolicy = EncryptionPolicy.RequireEncryption,
                ServerCertificateSelectionCallback = (_, name) =>
                    _certificateProvider.GetCertificate(string.IsNullOrWhiteSpace(name) ? "fluxzy.io" : name)
            }, token);

            if (secureStream.NegotiatedApplicationProtocol == SslApplicationProtocol.Http2) {
                var firstRequest = await Http2FirstRequestReader.Read(secureStream, token);

                request.Read = true;
                request.H2Fingerprint = firstRequest.Fingerprint;
                request.UserAgent = ReadUserAgent(firstRequest.Header);

                await Http2FirstRequestReader.WriteTextResponse(
                    secureStream, firstRequest.StreamIdentifier,
                    Encoding.UTF8.GetBytes(_page(ToClient(clientHello, request))), token);

                await secureStream.ShutdownAsync();

                answered();

                await ReadUntilClosed(secureStream, token);

                return;
            }

            var requestHeader = await ReadRequestHeader(secureStream, token);

            request.Read = requestHeader.Length != 0;
            request.UserAgent = ReadUserAgent(requestHeader);

            var body = Encoding.UTF8.GetBytes(_page(ToClient(clientHello, request)));

            var header = Encoding.ASCII.GetBytes(
                "HTTP/1.1 200 OK\r\n" +
                "Content-Type: text/plain; charset=utf-8\r\n" +
                $"Content-Length: {body.Length}\r\n" +
                "Cache-Control: no-store\r\n" +
                "Connection: close\r\n\r\n");

            await secureStream.WriteAsync(header, token);
            await secureStream.WriteAsync(body, token);
            await secureStream.ShutdownAsync();

            answered();

            await ReadUntilClosed(secureStream, token);
        }

        /// <summary>
        /// Reads what the client still sends until it closes the connection, for a moment at
        /// most. A connection closed while it holds data that was not read is reset, and the
        /// client can lose the answer it has not read yet. An HTTP/2 client goes on sending
        /// after its request: the acknowledgement of the settings it got, for one.
        /// </summary>
        private static async Task ReadUntilClosed(Stream stream, CancellationToken token)
        {
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(token);

            timeoutSource.CancelAfter(CloseTimeout);

            var buffer = new byte[4096];

            try {
                while (await stream.ReadAsync(buffer, timeoutSource.Token) > 0) {
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException
                                           or ObjectDisposedException) {
                // Closed in its own way, or still open: the answer had the time to be read
            }
        }

        /// <summary>
        /// What the request of a connection told of its client
        /// </summary>
        private sealed class Request
        {
            public bool Read { get; set; }

            public string? UserAgent { get; set; }

            public H2Fingerprint? H2Fingerprint { get; set; }
        }

        private static async Task<string> ReadRequestHeader(Stream stream, CancellationToken token)
        {
            var buffer = new byte[MaxRequestHeaderLength];
            var filled = 0;

            while (filled < buffer.Length) {
                var read = await stream.ReadAsync(buffer.AsMemory(filled), token);

                if (read == 0) {
                    break;
                }

                filled += read;

                if (buffer.AsSpan(0, filled).IndexOf("\r\n\r\n"u8) >= 0) {
                    break;
                }
            }

            return Encoding.Latin1.GetString(buffer, 0, filled);
        }

        private static string? ReadUserAgent(string requestHeader)
        {
            const string headerName = "user-agent:";

            var line = requestHeader
                       .Split("\r\n")
                       .Skip(1)
                       .FirstOrDefault(l => l.StartsWith(headerName, StringComparison.OrdinalIgnoreCase));

            var value = line?.Substring(headerName.Length).Trim();

            return string.IsNullOrEmpty(value) ? null : value;
        }

        /// <summary>
        /// Stops accepting, and gives the connections in progress a moment to be reported
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            foreach (var listener in _listeners) {
                listener.Stop();
            }

            for (var i = 0; i < 20 && Volatile.Read(ref _pending) > 0; i++) {
                await Task.Delay(50);
            }

            _stopSource.Cancel();

            await Task.WhenAll(_acceptLoops);

            _stopSource.Dispose();
        }
    }
}
