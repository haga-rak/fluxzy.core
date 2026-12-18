// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Fluxzy.Core.ClientHello
{
    /// <summary>
    ///     What to extract from a ClientHello.
    /// </summary>
    [Flags]
    internal enum ClientHelloParts
    {
        None = 0,
        ServerName = 1,
        Fingerprint = 2
    }

    /// <summary>
    ///     The outcome of reading the first bytes of a client.
    /// </summary>
    internal sealed class ClientHelloReadResult
    {
        public ClientHelloReadResult(
            Stream stream, bool hasData, bool isTlsHandshake, ClientHelloParseStatus status,
            string? serverName, TlsClientHelloFingerprint? fingerprint)
        {
            Stream = stream;
            HasData = hasData;
            IsTlsHandshake = isTlsHandshake;
            Status = status;
            ServerName = serverName;
            Fingerprint = fingerprint;
        }

        /// <summary>
        ///     The stream to use from now on: it gives back every byte that was read, then
        ///     continues on the original stream.
        /// </summary>
        public Stream Stream { get; }

        /// <summary>
        ///     False when not a single byte was read: the client closed the connection, or stayed
        ///     silent for the whole wait. Nothing is then known about what it speaks, and
        ///     <see cref="Stream" /> is the original stream.
        /// </summary>
        public bool HasData { get; }

        /// <summary>
        ///     True when the first byte announces a TLS handshake record.
        /// </summary>
        public bool IsTlsHandshake { get; }

        /// <summary>
        ///     <see cref="ClientHelloParseStatus.Success" /> when a whole ClientHello was read and parsed.
        /// </summary>
        public ClientHelloParseStatus Status { get; }

        /// <summary>
        ///     The host name of the server_name extension, when asked for and present.
        /// </summary>
        public string? ServerName { get; }

        /// <summary>
        ///     The fingerprint, when asked for and the ClientHello was parsed.
        /// </summary>
        public TlsClientHelloFingerprint? Fingerprint { get; }
    }

    /// <summary>
    ///     Reads the ClientHello a client sends first, without taking it away from whoever does
    ///     the handshake afterwards.
    ///     The reader waits for exactly the bytes a TLS server needs before it can answer: the
    ///     records that carry the ClientHello. It gives up as soon as the data cannot be one.
    ///     In all cases the bytes that were read are given back by the returned stream.
    /// </summary>
    internal sealed class ClientHelloReader
    {
        // A ClientHello with a post-quantum key share is below 2 KB.
        private const int InitialBufferLength = 4096;

        private const byte HandshakeContentType = 0x16;

        private readonly ClientHelloFingerprintCache _cache;

        public ClientHelloReader(ClientHelloFingerprintCache cache)
        {
            _cache = cache;
        }

        /// <param name="stream">The connection with the client, positioned on its first byte.</param>
        /// <param name="parts">What to extract.</param>
        /// <param name="maxWait">
        ///     Null to wait for the client as long as <paramref name="token" /> allows: an error on
        ///     the stream then surfaces as for any read.
        ///     Otherwise the longest time to wait, and the read becomes best effort: when the
        ///     time is elapsed, or on any error, it ends quietly with what was read so far.
        /// </param>
        /// <param name="token"></param>
        public async ValueTask<ClientHelloReadResult> ReadAsync(
            Stream stream, ClientHelloParts parts, TimeSpan? maxWait, CancellationToken token)
        {
            var buffer = ArrayPool<byte>.Shared.Rent(InitialBufferLength);
            var filled = 0;
            var status = ClientHelloParseStatus.Incomplete;
            var frame = default(ClientHelloFrame);

            using var timeoutSource = maxWait == null ? null : CancellationTokenSource.CreateLinkedTokenSource(token);
            timeoutSource?.CancelAfter(maxWait!.Value);

            var readToken = timeoutSource?.Token ?? token;

            try {
                var required = 1;

                while (status == ClientHelloParseStatus.Incomplete) {
                    if (required > buffer.Length)
                        buffer = Grow(buffer, filled, required);

                    var read = await stream.ReadAsync(buffer.AsMemory(filled), readToken).ConfigureAwait(false);

                    if (read == 0)
                        break;

                    filled += read;

                    if (filled < required)
                        continue;

                    status = ClientHelloFraming.Inspect(buffer.AsSpan(0, filled), out frame);
                    required = frame.RequiredLength;
                }
            }
            catch when (maxWait != null) {
                // Best effort: whatever was read is given back below.
            }
            catch {
                ArrayPool<byte>.Shared.Return(buffer);

                throw;
            }

            if (filled == 0) {
                ArrayPool<byte>.Shared.Return(buffer);

                return new ClientHelloReadResult(stream, false, false, status, null, null);
            }

            string? serverName = null;
            TlsClientHelloFingerprint? fingerprint = null;

            if (status == ClientHelloParseStatus.Success)
                status = Parse(buffer.AsSpan(0, filled), frame, parts, out serverName, out fingerprint);

            return new ClientHelloReadResult(
                new PrefixedStream(stream, buffer, filled), true,
                buffer[0] == HandshakeContentType, status, serverName, fingerprint);
        }

        private ClientHelloParseStatus Parse(
            ReadOnlySpan<byte> data, ClientHelloFrame frame, ClientHelloParts parts,
            out string? serverName, out TlsClientHelloFingerprint? fingerprint)
        {
            serverName = null;
            fingerprint = null;

            // Only a ClientHello spread over several records has to be copied to be parsed.
            var rented = frame.RecordCount > 1 ? ArrayPool<byte>.Shared.Rent(frame.HandshakeLength) : null;

            try {
                if (!ClientHelloFraming.TryGetHandshake(data, frame, rented, out var handshake))
                    return ClientHelloParseStatus.Malformed;

                var status = ClientHelloParser.TryParse(handshake, out var view);

                if (status != ClientHelloParseStatus.Success)
                    return status;

                if ((parts & ClientHelloParts.ServerName) != 0 && !view.ServerName.IsEmpty)
                    serverName = Encoding.ASCII.GetString(view.ServerName);

                if ((parts & ClientHelloParts.Fingerprint) != 0)
                    fingerprint = _cache.GetOrAdd(view);

                return ClientHelloParseStatus.Success;
            }
            finally {
                if (rented != null)
                    ArrayPool<byte>.Shared.Return(rented);
            }
        }

        private static byte[] Grow(byte[] buffer, int filled, int required)
        {
            var larger = ArrayPool<byte>.Shared.Rent(required);

            buffer.AsSpan(0, filled).CopyTo(larger);
            ArrayPool<byte>.Shared.Return(buffer);

            return larger;
        }
    }
}
