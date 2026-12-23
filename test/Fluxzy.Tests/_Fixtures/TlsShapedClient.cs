// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Clients.H2;
using Fluxzy.Clients.Ssl;
using Fluxzy.Clients.Ssl.BouncyCastle;

namespace Fluxzy.Tests._Fixtures
{
    internal sealed record ShapedResponse(int StatusCode, IReadOnlyDictionary<string, string> Headers, string Body);

    /// <summary>
    ///     An HTTP client whose ClientHello is chosen by the test: it opens a tunnel through a
    ///     proxy, does the TLS handshake with the BouncyCastle engine and the given settings,
    ///     then sends one request. Each request has its own connection to the proxy.
    ///     The ClientHello offers HTTP/2 and HTTP/1.1, as the clients it is taken from do, and
    ///     the request is sent with the protocol the server picked. Over HTTP/2 the connection
    ///     opens with <see cref="DefaultH2Fingerprint" />, unless another one is given.
    ///     The certificate it gets, issued by the proxy, is not validated.
    /// </summary>
    internal static class TlsShapedClient
    {
        /// <summary>
        ///     What the client sends when HTTP/2 is picked and the test did not choose.
        /// </summary>
        public static readonly H2Fingerprint DefaultH2Fingerprint = H2Fingerprint.Parse(
            "1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p", new H2StreamPriority(256, 0, true));

        public static async Task<ShapedResponse> Get(
            IPEndPoint proxy, string host, int port, string path, AdvancedTlsSettings settings,
            string? userAgent = null, H2Fingerprint? h2Fingerprint = null)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var client = new TcpClient();

            await client.ConnectAsync(proxy.Address, proxy.Port, timeout.Token);

            var stream = client.GetStream();

            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                $"CONNECT {host}:{port} HTTP/1.1\r\nHost: {host}:{port}\r\n\r\n"), timeout.Token);

            var connectResponse = await ReadHeader(stream, timeout.Token);

            if (!connectResponse.StartsWith("HTTP/1.1 200", StringComparison.Ordinal))
                throw new InvalidOperationException($"The proxy refused the tunnel: {connectResponse}");

            return await Get(stream, host, port, path, settings, userAgent, h2Fingerprint, timeout.Token);
        }

        /// <summary>
        ///     The same request, sent to a TLS server without a proxy in between.
        /// </summary>
        public static async Task<ShapedResponse> GetDirect(
            IPEndPoint server, string host, string path, AdvancedTlsSettings settings, string? userAgent = null,
            H2Fingerprint? h2Fingerprint = null)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var client = new TcpClient();

            await client.ConnectAsync(server.Address, server.Port, timeout.Token);

            return await Get(
                client.GetStream(), host, server.Port, path, settings, userAgent, h2Fingerprint, timeout.Token);
        }

        private static async Task<ShapedResponse> Get(
            Stream stream, string host, int port, string path, AdvancedTlsSettings settings, string? userAgent,
            H2Fingerprint? h2Fingerprint, CancellationToken token)
        {
            var options = new SslConnectionBuilderOptions(
                host, SslProtocols.None, UpstreamHelloRecorder.Http2AndHttp11, null, true, null, false, settings);

            using var connection = await new BouncyCastleConnectionBuilder().AuthenticateAsClient(
                stream, options, _ => { }, token);

            if (connection.ApplicationProtocol == System.Net.Security.SslApplicationProtocol.Http2) {
                await using var h2Client = await H2ShapedClient.Over(
                    connection.Stream, host, port, h2Fingerprint ?? DefaultH2Fingerprint, token);

                var h2Response = await h2Client.Get(path, userAgent == null
                    ? null
                    : new[] { new KeyValuePair<string, string>("user-agent", userAgent) });

                var h2Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                foreach (var field in h2Response.Headers) {
                    h2Headers[field.Key] = field.Value;
                }

                return new ShapedResponse(h2Response.StatusCode, h2Headers, h2Response.BodyText);
            }

            var userAgentHeader = userAgent == null ? string.Empty : $"User-Agent: {userAgent}\r\n";

            await connection.Stream.WriteAsync(Encoding.ASCII.GetBytes(
                $"GET {path} HTTP/1.1\r\nHost: {host}:{port}\r\n{userAgentHeader}Connection: close\r\n\r\n"),
                token);

            var header = await ReadHeader(connection.Stream, token);
            var lines = header.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            for (var i = 1; i < lines.Length; i++) {
                var separator = lines[i].IndexOf(':');

                headers[lines[i].Substring(0, separator).Trim()] = lines[i].Substring(separator + 1).Trim();
            }

            using var reader = new StreamReader(connection.Stream, Encoding.UTF8);

            var body = headers.TryGetValue("Transfer-Encoding", out var encoding)
                       && encoding.Contains("chunked", StringComparison.OrdinalIgnoreCase)
                ? await ReadChunked(reader)
                : await ReadToEnd(reader);

            return new ShapedResponse(int.Parse(lines[0].Split(' ')[1]), headers, body);
        }

        /// <summary>
        ///     Reads up to the blank line, one byte at a time so as not to take from what follows.
        /// </summary>
        private static async Task<string> ReadHeader(Stream stream, CancellationToken token)
        {
            var result = new StringBuilder();
            var buffer = new byte[1];

            while (!result.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal)) {
                if (await stream.ReadAsync(buffer, token) == 0)
                    throw new IOException($"The connection ended in the middle of a header: {result}");

                result.Append((char) buffer[0]);
            }

            return result.ToString();
        }

        private static async Task<string> ReadChunked(StreamReader reader)
        {
            var result = new StringBuilder();

            while (true) {
                var sizeLine = await reader.ReadLineAsync();
                var size = Convert.ToInt32(sizeLine!.Split(';')[0].Trim(), 16);

                if (size == 0)
                    return result.ToString();

                var chunk = new char[size];
                var read = 0;

                while (read < size) {
                    var count = await reader.ReadAsync(chunk, read, size - read);

                    if (count == 0)
                        throw new IOException("The connection ended in the middle of a chunk");

                    read += count;
                }

                result.Append(chunk);
                await reader.ReadLineAsync();
            }
        }

        /// <summary>
        ///     The proxy may close without a TLS close_notify, which the engine reports as an error.
        /// </summary>
        private static async Task<string> ReadToEnd(StreamReader reader)
        {
            var result = new StringBuilder();
            var buffer = new char[4096];

            try {
                while (true) {
                    var count = await reader.ReadAsync(buffer, 0, buffer.Length);

                    if (count == 0)
                        break;

                    result.Append(buffer, 0, count);
                }
            }
            catch (IOException) {
            }

            return result.ToString();
        }
    }
}
