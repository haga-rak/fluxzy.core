// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Clients.H2.Frames;
using Fluxzy.Core;
using Org.BouncyCastle.Utilities.IO;

namespace Fluxzy.Clients.H2
{
    internal class StreamPool : IDisposable, IAsyncDisposable
    {
        private readonly SemaphoreSlim _maxConcurrentStreamBarrier;
        private readonly ConcurrentDictionary<int, StreamWorker> _runningStreams = new();

        private int _lastStreamIdentifier;
        private volatile bool _draining;

        private int _overallWindowSize;

        private readonly int _connectionWindowUpdateThreshold;

        public StreamPool(StreamContext context)
        {
            Context = context;
            _maxConcurrentStreamBarrier = new SemaphoreSlim(context.Setting.Remote.SettingsMaxConcurrentStreams);

            // Stream identifiers go two by two from the first one.
            _lastStreamIdentifier = context.Fingerprint.FirstStreamIdentifier - 2;

            var connectionWindowSize = context.Fingerprint.ConnectionWindowSize;

            _connectionWindowUpdateThreshold = (int) (0.5 * connectionWindowSize);

            // The count of received bytes starts almost one window ahead, so the first DATA
            // frame is answered with a WINDOW_UPDATE of about a full window. With a window
            // large enough for that update to take it above what the protocol allows, which
            // the remote answers with FLOW_CONTROL_ERROR, the count starts at zero. It also
            // does on a connection that follows the fingerprint of a client: a browser only
            // gives back what it received, once that is more than half its window.
            var headStart = connectionWindowSize - context.Setting.Local.MaxFrameSize;

            _overallWindowSize =
                context.Setting.Fingerprint == null
                && (long) connectionWindowSize + headStart + H2Helper.MaxMaxFrameSize <= int.MaxValue
                    ? headStart
                    : 0;
        }

        public StreamContext Context { get; }

        // WARNING : to be improved, may be extreme volatile
        public int ActiveStreamCount => _runningStreams.Count;

        internal Exception? GoAwayException { get; private set; }

        internal int LastStreamIdentifier => _lastStreamIdentifier;

        /// <summary>
        ///     Last stream id the peer reported as processed in a received GOAWAY.
        ///     <c>int.MaxValue</c> until a GOAWAY arrives (meaning "all current streams are
        ///     in range"). After GOAWAY, streams with <c>id &gt; PeerLastStreamId</c> are
        ///     guaranteed by RFC 9113 §6.8 to not have been processed and are safe to retry.
        /// </summary>
        internal int PeerLastStreamId { get; private set; } = int.MaxValue;

        internal bool IsDraining => _draining;

        public ValueTask DisposeAsync()
        {
            return default;
        }

        public void Dispose()
        {
            _maxConcurrentStreamBarrier.Dispose();
        }

        public bool TryGetExistingActiveStream(int streamIdentifier, out StreamWorker? result)
        {
            return _runningStreams.TryGetValue(streamIdentifier, out result);
        }

        private async ValueTask<StreamWorker> CreateActiveStreamAsync(
            Exchange exchange,
            CancellationToken callerCancellationToken,
            SemaphoreSlim ongoingStreamInit, CancellationTokenSource resetTokenSource)
        {
            if (_draining)
                throw new ConnectionCloseException(
                    "This connection is draining after receiving GOAWAY", GoAwayException);

            await ongoingStreamInit.WaitAsync(callerCancellationToken).ConfigureAwait(false);

            var streamId = Interlocked.Add(ref _lastStreamIdentifier, 2);

            var activeStream = new StreamWorker(streamId, this, exchange, resetTokenSource);

            _runningStreams[streamId] = activeStream;

            return activeStream;
        }

        /// <summary>
        ///     Get or create  active stream
        /// </summary>
        /// <returns></returns>
        public async ValueTask<StreamWorker> CreateNewStreamProcessing(
            Exchange exchange,
            CancellationToken callerCancellationToken, SemaphoreSlim ongoingStreamInit,
            CancellationTokenSource resetTokenSource)
        {
            if (_draining)
                throw new ConnectionCloseException(
                    "This connection is draining after receiving GOAWAY", GoAwayException);

            if (!_maxConcurrentStreamBarrier.Wait(TimeSpan.Zero))
                await _maxConcurrentStreamBarrier.WaitAsync(callerCancellationToken).ConfigureAwait(false);

            try {
                return await CreateActiveStreamAsync(
                                 exchange, callerCancellationToken, ongoingStreamInit, resetTokenSource)
                             .ConfigureAwait(false);
            }
            catch {
                // The concurrency permit was acquired above, but stream setup failed before
                // the StreamWorker was registered in _runningStreams — so NotifyDispose (the
                // sole release path) will never run for it. Release here; otherwise a setup
                // cancelled by the caller/pool token (HttpClient timeouts, client aborts, a
                // GOAWAY flipping the pool to draining) permanently leaks a permit. On a
                // long-lived pool the permits drain to zero and every new stream stalls,
                // producing the escalating OperationCanceledException of
                // haga-rak/fluxzy.core#634.
                _maxConcurrentStreamBarrier.Release();
                throw;
            }
        }

        public void NotifyDispose(StreamWorker streamWorker)
        {
            // reset can happens here

            if (_runningStreams.TryRemove(streamWorker.StreamIdentifier, out _)) {
                _maxConcurrentStreamBarrier.Release();
                streamWorker.Dispose();
            }
        }

        public void NotifyInitialWindowChange(int newInitialWindow)
        {
            foreach (var kvp in _runningStreams)
            {
                StreamWorker worker = kvp.Value;
                worker.RemoteWindowSize.UpdateInitialWindowSize(newInitialWindow);
            }
        }

        /// <summary>
        ///     Record a received GOAWAY from the remote peer. Always flips the pool to
        ///     draining (no new streams), persists the peer-reported last-processed
        ///     stream id, and proactively abandons any in-flight streams whose id
        ///     exceeds it — per RFC 9113 §6.8 those streams were not processed by the
        ///     server and are safe to retry on a fresh connection.
        /// </summary>
        /// <param name="peerLastStreamId">The <c>LastStreamId</c> field of the GOAWAY.</param>
        /// <param name="errorCode">The error code carried by the GOAWAY.</param>
        /// <param name="cause">
        ///     Non-null for error-coded GOAWAYs. Becomes the inner exception of the
        ///     retryable <see cref="ConnectionCloseException"/> surfaced to callers.
        /// </param>
        public void OnRemoteGoAway(int peerLastStreamId, H2ErrorCode errorCode, Exception? cause)
        {
            PeerLastStreamId = peerLastStreamId;
            GoAwayException = cause;
            _draining = true;

            foreach (var kvp in _runningStreams) {
                if (kvp.Key > peerLastStreamId) {
                    kvp.Value.AbandonAsRetryable(cause);
                }
            }
        }

        public int ShouldWindowUpdate(int dataLength)
        {
            var newValue = Interlocked.Add(ref _overallWindowSize, dataLength);
            if (newValue > _connectionWindowUpdateThreshold) {
                // CAS to claim the accumulated value
                var claimed = Interlocked.Exchange(ref _overallWindowSize, 0);

                if (claimed > 0)
                    return claimed;
            }

            return 0;
        }
    }
}
