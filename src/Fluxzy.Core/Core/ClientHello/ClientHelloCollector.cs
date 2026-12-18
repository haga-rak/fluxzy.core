// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Fluxzy.Core.ClientHello
{
    /// <summary>
    ///     Decides, for each connection, whether the ClientHello is read and where, according to
    ///     what the active rules need at that moment.
    /// </summary>
    internal sealed class ClientHelloCollector
    {
        public static readonly TimeSpan DefaultBoundedWait = TimeSpan.FromSeconds(5);

        private readonly Func<ClientHelloCaptureMode> _captureMode;
        private readonly ClientHelloReader _reader;

        public ClientHelloCollector(
            Func<ClientHelloCaptureMode> captureMode, ClientHelloFingerprintCache? cache = null,
            TimeSpan? boundedWait = null)
        {
            _captureMode = captureMode;
            _reader = new ClientHelloReader(cache ?? new ClientHelloFingerprintCache());
            BoundedWait = boundedWait ?? DefaultBoundedWait;
        }

        /// <summary>
        ///     How long a ClientHello is waited for when it is read before knowing whether the
        ///     client speaks TLS at all. A client that stays silent (a tunnel carrying a protocol
        ///     where the server talks first) is then served as if nothing had been read.
        /// </summary>
        public TimeSpan BoundedWait { get; }

        /// <summary>
        ///     A collector that never collects a fingerprint. It still serves the recovery of the
        ///     server name, which does not depend on the rules.
        /// </summary>
        public static ClientHelloCollector Disabled { get; } = new(() => ClientHelloCaptureMode.None);

        public ClientHelloCaptureMode CaptureMode => _captureMode();

        /// <summary>
        ///     To call before the exchange context of a tunnel is created. Returns null when
        ///     nothing has to be read at that point, in which case the stream is untouched.
        /// </summary>
        /// <param name="stream"></param>
        /// <param name="recoverServerName">True when the server name is needed to name the authority.</param>
        /// <param name="token"></param>
        public async ValueTask<ClientHelloReadResult?> ReadBeforeAuthorityRulesAsync(
            Stream stream, bool recoverServerName, CancellationToken token)
        {
            var captureMode = _captureMode();

            if (!recoverServerName && captureMode != ClientHelloCaptureMode.BeforeAuthorityRules)
                return null;

            var parts = ClientHelloParts.None;

            if (recoverServerName)
                parts |= ClientHelloParts.ServerName;

            // The bytes are read once: take the fingerprint now if anybody needs it later.
            if (captureMode != ClientHelloCaptureMode.None)
                parts |= ClientHelloParts.Fingerprint;

            return await _reader.ReadAsync(stream, parts, BoundedWait, token).ConfigureAwait(false);
        }

        /// <summary>
        ///     To call once it is decided that fluxzy terminates TLS, right before the handshake.
        ///     Returns null when nobody needs the fingerprint, in which case the stream is untouched.
        /// </summary>
        public async ValueTask<ClientHelloReadResult?> ReadInHandshakeAsync(Stream stream, CancellationToken token)
        {
            if (_captureMode() == ClientHelloCaptureMode.None)
                return null;

            return await _reader.ReadAsync(stream, ClientHelloParts.Fingerprint, null, token).ConfigureAwait(false);
        }
    }
}
