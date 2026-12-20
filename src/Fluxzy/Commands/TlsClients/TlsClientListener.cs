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
using Fluxzy.Core;
using Fluxzy.Core.ClientHello;

namespace Fluxzy.Cli.Commands.TlsClients
{
    /// <summary>
    /// A client that connected to a <see cref="TlsClientListener" />
    /// </summary>
    internal sealed class ListenedClient
    {
        public ListenedClient(TlsClientHelloFingerprint fingerprint, string? serverName, string? userAgent)
        {
            Fingerprint = fingerprint;
            ServerName = serverName;
            UserAgent = userAgent;
        }

        public TlsClientHelloFingerprint Fingerprint { get; }

        public string? ServerName { get; }

        /// <summary>
        /// Null when the client sent no request: it gave up in the handshake, typically because
        /// it does not trust the certificate, or it sent no User-Agent header
        /// </summary>
        public string? UserAgent { get; }
    }

    /// <summary>
    /// Answers TLS connections to tell which ClientHello opened them. The ClientHello is read
    /// with the reader of the proxy, so a fingerprint is the one a proxy gives to the same
    /// client. The handshake is then completed with a certificate of the fluxzy authority and
    /// the client gets its fingerprint as a text page. A client is reported whether or not it
    /// goes that far.
    /// </summary>
    internal sealed class TlsClientListener : IAsyncDisposable
    {
        private static readonly TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(10);

        private static readonly List<SslApplicationProtocol> Http11 = new() { SslApplicationProtocol.Http11 };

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

            string? userAgent = null;

            try {
                userAgent = await Answer(clientHello, token);
            }
            catch (Exception ex) when (ex is IOException or AuthenticationException or SocketException
                                           or OperationCanceledException or ObjectDisposedException) {
                // The ClientHello was read, which is what is reported
            }

            _onClient(new ListenedClient(clientHello.Fingerprint, clientHello.ServerName, userAgent));
        }

        /// <summary>
        /// Completes the handshake, reads the request and answers it. Returns the User-Agent
        /// header of the request.
        /// </summary>
        private async Task<string?> Answer(ClientHelloReadResult clientHello, CancellationToken token)
        {
            await using var secureStream = new SslStream(clientHello.Stream, true);

            await secureStream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions {
                ApplicationProtocols = Http11,
                ClientCertificateRequired = false,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                EncryptionPolicy = EncryptionPolicy.RequireEncryption,
                ServerCertificateSelectionCallback = (_, name) =>
                    _certificateProvider.GetCertificate(string.IsNullOrWhiteSpace(name) ? "fluxzy.io" : name)
            }, token);

            var userAgent = ReadUserAgent(await ReadRequestHeader(secureStream, token));

            var body = Encoding.UTF8.GetBytes(
                _page(new ListenedClient(clientHello.Fingerprint!, clientHello.ServerName, userAgent)));

            var header = Encoding.ASCII.GetBytes(
                "HTTP/1.1 200 OK\r\n" +
                "Content-Type: text/plain; charset=utf-8\r\n" +
                $"Content-Length: {body.Length}\r\n" +
                "Cache-Control: no-store\r\n" +
                "Connection: close\r\n\r\n");

            await secureStream.WriteAsync(header, token);
            await secureStream.WriteAsync(body, token);
            await secureStream.ShutdownAsync();

            return userAgent;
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
