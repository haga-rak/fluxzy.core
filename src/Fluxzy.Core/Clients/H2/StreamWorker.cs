// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers;
using System.IO;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Clients.H2.Encoder;
using Fluxzy.Clients.H2.Frames;
using Fluxzy.Core;
using Fluxzy.Logging;
using Fluxzy.Misc.ResizableBuffers;
using Fluxzy.Misc.Streams;

namespace Fluxzy.Clients.H2
{
    internal sealed class StreamWorker : IDisposable
    {
        private readonly Exchange _exchange;

        // One-shot "response headers arrived" signal. Must stay idempotent: on a
        // body-less response, ProcessResponse can skip the wait and dispose this
        // stream before the read loop signals, so a second signal must be a no-op
        // (a SemaphoreSlim(0, 1) here threw and killed the connection read loop).
        private readonly TaskCompletionSource _headerReceived =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        
        private Pipe? _pipeResponseBody;
        private readonly CancellationTokenSource _resetTokenSource;

        private bool _responseBodyCompleted;

        private int _disposed;
        private bool _firstBodyFragment = true;

        private byte[]? _headerBuffer;

        private bool _headerEndedStream;
        private bool _noBodyStream;

        // Written by the read loop before the signal, read cross-thread by the
        // skip gate and the post-wait re-checks in ProcessResponse.
        private volatile bool _responseHeadersComplete;

        private volatile bool _abandonedByGoAway;
        private Exception? _abandonInnerCause;

        private Task? _headerWriteTask;
        private int _cancelledByCaller;

        private int _totalBodyReceived;

        private int _totalHeaderReceived;

        private int _totalSendOnStream;

        private int _streamWindowUpdateThreshold;

        public StreamWorker(
            int streamIdentifier,
            StreamPool parent,
            Exchange exchange, CancellationTokenSource resetTokenSource)
        {
            StreamIdentifier = streamIdentifier;
            Parent = parent;
            _exchange = exchange;
            _resetTokenSource = resetTokenSource;
            _streamWindowUpdateThreshold = Math.Max(1, parent.Context.Fingerprint.StreamWindowSize / 2);

            RemoteWindowSize = new WindowSizeHolder(parent.Context.Setting.Remote.WindowSize,
                streamIdentifier);
            
        }

        internal Pipe? ResponseBodyPipeForTests => Volatile.Read(ref _pipeResponseBody);

        public int StreamIdentifier { get; }

        public byte StreamPriority { get; private set; }

        public int StreamDependency { get; private set; }

        public bool Exclusive { get; private set; }

        public WindowSizeHolder RemoteWindowSize { get; }

        public StreamPool Parent { get; }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            
            RemoteWindowSize?.Dispose();

            if (_headerBuffer != null) {
                ArrayPool<byte>.Shared.Return(_headerBuffer);
                _headerBuffer = null;
            }

            // Unblocks a parked ProcessResponse waiter. Idempotent.
            _headerReceived.TrySetResult();
        }

        private async ValueTask<int> BookWindowSize(int requestedBodyLength, CancellationToken cancellationToken)
        {
            if (requestedBodyLength == 0)
                return 0;

            var streamWindow = await RemoteWindowSize
                                            .BookWindowSize(requestedBodyLength, cancellationToken)
                                            .ConfigureAwait(false);

            if (streamWindow == 0)
                return 0;

            var overallWindow = await Parent.Context.OverallWindowSizeHolder
                                            .BookWindowSize(streamWindow, cancellationToken)
                                            .ConfigureAwait(false);

            // Refund the stream window for any bytes the overall window couldn't grant,
            // otherwise they are permanently lost and the stream window gradually drains to zero.
            if (overallWindow < streamWindow)
                RemoteWindowSize.UpdateWindowSize(streamWindow - overallWindow);

            return overallWindow;
        }

        public void NotifyStreamWindowUpdate(int windowSizeUpdateValue)
        {
            RemoteWindowSize.UpdateWindowSize(windowSizeUpdateValue);
        }

        /// <summary>
        ///     True once <see cref="AbandonAsRetryable"/> has been called — the server's
        ///     GOAWAY indicated this stream was not processed.
        /// </summary>
        internal bool AbandonedByGoAway => _abandonedByGoAway;

        internal Exception? AbandonInnerCause => _abandonInnerCause;

        /// <summary>
        ///     Proactively fail this stream as retryable because the remote sent GOAWAY
        ///     with a <c>LastStreamId</c> below this stream's id. RFC 9113 §6.8 guarantees
        ///     the server did not process it, so the orchestrator may safely reissue the
        ///     exchange on a new connection.
        ///     <para>
        ///         Sets the abandon marker and cancels the stream's CTS so any in-flight
        ///         awaits (header-received signal, window booking, body read) unblock
        ///         with <see cref="OperationCanceledException"/>. The OCE catch paths
        ///         upstream check <see cref="AbandonedByGoAway"/> and rewrap as
        ///         <see cref="ConnectionCloseException"/> before returning to
        ///         <see cref="H2ConnectionPool.Send"/>.
        ///     </para>
        /// </summary>
        internal void AbandonAsRetryable(Exception? goAwayCause)
        {
            _abandonInnerCause = goAwayCause;
            _abandonedByGoAway = true;

            if (!_resetTokenSource.IsCancellationRequested) {
                try {
                    _resetTokenSource.Cancel();
                }
                catch (ObjectDisposedException) {
                    // CTS already disposed — stream is tearing down on another path.
                }
            }
        }

        // RST_STREAM must follow HEADERS on the wire, so it waits for that write.
        internal void CancelByCaller()
        {
            if (Interlocked.Exchange(ref _cancelledByCaller, 1) != 0)
                return;

            var headerWriteTask = _headerWriteTask;

            if (headerWriteTask == null)
                return;

            if (headerWriteTask.IsCompletedSuccessfully) {
                ResetByCaller(H2ErrorCode.Cancel);
                return;
            }

            headerWriteTask.ContinueWith(
                _ => ResetByCaller(H2ErrorCode.Cancel),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnRanToCompletion,
                TaskScheduler.Default);
        }

        public void ResetByCaller(H2ErrorCode reason = H2ErrorCode.StreamClosed)
        {
            var buffer = new byte[13];

            var frame = new RstStreamFrame(StreamIdentifier, reason);

            frame.Write(buffer);

            var writeTask = new WriteTask(
                H2FrameType.RstStream,
                StreamIdentifier,
                StreamPriority,
                StreamDependency,
                buffer);

            Parent.Context.UpStreamChannel(ref writeTask);
        }

        public void ResetRequest(H2ErrorCode errorCode)
        {
            if (!_resetTokenSource.IsCancellationRequested)
                _resetTokenSource.Cancel();

            var error = new ExchangeException($"Receive RST : {errorCode} from server");

            // Complete the body cleanly: some servers reset instead of sending
            // END_STREAM after a full response, and the proxy must relay what was
            // received. The reset still faults ExchangeCompletionSource below.
            CompleteResponseBody();

            if (errorCode != H2ErrorCode.NoError) {
                var value = _exchange.Request.Header.GetHttp11Header().ToString();

                if (_exchange.Response.Header != null)
                    value += _exchange.Response.Header.GetHttp11Header().ToString();
            }

            _exchange.ExchangeCompletionSource
                     .TrySetException(error);

            Parent.NotifyDispose(this);
        }

        public void SetPriority(ref PriorityFrame priorityFrame)
        {
            StreamDependency = priorityFrame.StreamDependency;
            StreamPriority = priorityFrame.Weight;
            Exclusive = priorityFrame.Exclusive;
        }

        public (Task Sent, bool EndStream) EnqueueRequestHeader(
            Exchange exchange, RsBuffer buffer, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();

            var endStream = exchange.Request.Header.ContentLength == 0 ||
                            exchange.Request.Body == null ||
                            (exchange.Request.Body.CanSeek && exchange.Request.Body.Length == 0);

            _headerEndedStream = endStream;

            var readyToBeSent = Parent.Context.HeaderEncoder.Encode(
                new HeaderEncodingJob(exchange.Request.Header.GetHttp11Header(), StreamIdentifier, StreamDependency,
                    exchange.Context?.MirroredHPackProfile),
                buffer, endStream);

            // The encoder writes into the caller-owned pooled RsBuffer. Materialize the
            // packetized header before enqueue so caller cancellation may return that
            // buffer without racing an in-flight transport write.
            var ownedHeader = readyToBeSent.ToArray();
            var headerLength = ownedHeader.Length;

            if (exchange.Context?.MirroredStreamWindow is { } clientStreamWindow)
                ownedHeader = WithStreamWindowUpdates(ownedHeader, clientStreamWindow);

            exchange.Metrics.RequestHeaderSending = ITimingProvider.Default.Instant();
            exchange.Metrics.RequestHeaderLength = headerLength;

            FluxzyLogEvents.LogRequestSending(Parent.Context.Logger, exchange);

            var writeHeaderTask = new WriteTask(H2FrameType.Headers, StreamIdentifier, StreamPriority,
                StreamDependency, ownedHeader);

            Parent.Context.UpStreamChannel(ref writeHeaderTask);
            _headerWriteTask = writeHeaderTask.DoneTask;

            return (
                CompleteRequestHeaderWrite(
                    writeHeaderTask.DoneTask, headerLength, token),
                endStream);
        }

        private async Task CompleteRequestHeaderWrite(
            Task writeTask, int headerLength, CancellationToken token)
        {
            await writeTask.WaitAsync(token).ConfigureAwait(false);
            _exchange.Metrics.TotalSent += headerLength;

        }

        /// <summary>
        ///     Appends to HEADERS the WINDOW_UPDATE frames the client sends on a stream it
        ///     opens, so that they follow it on the wire whatever else is written. A client that
        ///     has not yet shown whether it sends any, and whose fingerprint announces a smaller
        ///     window than the one of fluxzy, gets the window of fluxzy: the response is
        ///     otherwise held to what a round trip lets through.
        /// </summary>
        private byte[] WithStreamWindowUpdates(byte[] headers, H2ClientStreamWindow clientStreamWindow)
        {
            const int frameLength = 13;

            var initial = Parent.Context.Fingerprint.StreamWindowSize;
            long window = initial;

            Span<int> increments = stackalloc int[H2ClientStreamWindow.MaxIncrementCount];
            var count = 0;

            foreach (var increment in clientStreamWindow.Increments) {
                if (count == increments.Length || window + increment > int.MaxValue)
                    break;

                window += increment;
                increments[count++] = increment;
            }

            if (count == 0 && !clientStreamWindow.Settled) {
                var own = Parent.Context.Setting.Local.WindowSize - initial;

                if (own > 0) {
                    window += own;
                    increments[count++] = own;
                }
            }

            if (count == 0)
                return headers;

            var result = new byte[headers.Length + count * frameLength];

            headers.CopyTo(result, 0);

            for (var i = 0; i < count; i++) {
                new WindowUpdateFrame(increments[i], StreamIdentifier)
                    .Write(result.AsSpan(headers.Length + i * frameLength));
            }

            _streamWindowUpdateThreshold = Math.Max(1, (int) (window / 2));

            return result;
        }

        public async ValueTask ProcessRequestBody(Exchange exchange, RsBuffer buffer, CancellationToken token)
        {
            // HEADERS already carried END_STREAM (e.g. Content-Length: 0). The stream is
            // half-closed (local) — sending any DATA frame now would be a PROTOCOL_ERROR
            // on a closed stream, so we must not enter the body loop. This matters for
            // clients like Firefox that send HEADERS + DATA[END_STREAM, 0] for zero-length
            // POSTs: Fluxzy exposes the empty request body as a non-seekable pipe stream,
            // which would otherwise trip the loop's "!CanSeek" entry condition.
            if (_headerEndedStream) {
                exchange.Metrics.RequestBodySent = ITimingProvider.Default.Instant();
                FluxzyLogEvents.LogRequestSent(Parent.Context.Logger, exchange, earlyResponse: false);
                return;
            }

            var totalSent = 0;
            var requestBodyStream = exchange.Request.Body;
            var bodyLength = exchange.Request.Header.ContentLength;
            var localBuffer = buffer.Memory;

            if (requestBodyStream != null
                && (!requestBodyStream.CanSeek || requestBodyStream.Length > 0)) {
                if (!requestBodyStream.CanSeek)
                    exchange.RequestBodyConsumptionStarted = true;

                while (true) {
                    var bookedSize = Math.Min(
                        Parent.Context.Setting.Remote.MaxFrameSize,
                        Math.Min(FluxzySharedSetting.H2MaxUploadPayloadSize, buffer.Buffer.Length - 9));

                    if (Volatile.Read(ref _disposed) != 0)
                        throw new TaskCanceledException("Stream cancellation request");

                    // We check wait for available Window Size from remote
                    bookedSize = await BookWindowSize(bookedSize, token)
                        .ConfigureAwait(false);

                    if (bookedSize == 0)
                        throw new TaskCanceledException("Stream cancellation request");

                    var dataFramePayloadLength = await requestBodyStream
                                                       .ReadAsync(buffer.Memory.Slice(9, bookedSize), token)
                                                       .ConfigureAwait(false);

                    var refund = bookedSize - dataFramePayloadLength;

                    if (bookedSize > dataFramePayloadLength) {
                        // window size refund 

                        RemoteWindowSize.UpdateWindowSize(refund);
                        Parent.Context.OverallWindowSizeHolder.UpdateWindowSize(refund);
                    }

                    var endStream = dataFramePayloadLength == 0;

                    if (bodyLength >= 0 && totalSent + dataFramePayloadLength >= bodyLength)
                        endStream = true;

                    new DataFrame(endStream ? HeaderFlags.EndStream : HeaderFlags.None, dataFramePayloadLength,
                        StreamIdentifier).WriteHeaderOnly(buffer.Memory.Span, dataFramePayloadLength);

                    var writeTaskBody = new WriteTask(H2FrameType.Data, StreamIdentifier,
                        StreamPriority, StreamDependency,
                        buffer.Memory.Slice(0, 9 + dataFramePayloadLength));

                    Parent.Context.UpStreamChannel(ref writeTaskBody);

                    totalSent += dataFramePayloadLength;

                    _exchange.Metrics.TotalSent += dataFramePayloadLength;

                    if (dataFramePayloadLength == 0 || endStream) {
                        await writeTaskBody.DoneTask.ConfigureAwait(false);
                        exchange.Metrics.RequestBodySent = ITimingProvider.Default.Instant();
                        FluxzyLogEvents.LogRequestSent(Parent.Context.Logger, exchange, earlyResponse: false);
                        return;
                    }

                    // This is for back pressure
                    await writeTaskBody.DoneTask.ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        ///     Ensure <see cref="_headerBuffer"/> is rented from <see cref="ArrayPool{T}.Shared"/>
        ///     and has at least <paramref name="requiredLength"/> capacity. Shared between the
        ///     response-header and trailer accumulation paths. Grows by renting a new array,
        ///     copying the existing prefix, and returning the old one.
        /// </summary>
        private void EnsureHeaderBuffer(int requiredLength)
        {
            if (_headerBuffer == null) {
                var initial = Math.Max(requiredLength, Parent.Context.Setting.MaxHeaderSize);
                _headerBuffer = ArrayPool<byte>.Shared.Rent(initial);
                return;
            }

            if (requiredLength <= _headerBuffer.Length)
                return;

            // Grow up to the negotiated MaxHeaderListSize
            var maxAllowed = Parent.Context.MaxHeaderListSize;

            if (requiredLength > maxAllowed)
                throw new H2Exception(
                    $"Response header size ({requiredLength}) exceeds negotiated maximum ({maxAllowed})",
                    H2ErrorCode.FrameSizeError);

            var newSize = Math.Min(Math.Max(requiredLength, _headerBuffer.Length * 2), maxAllowed);
            var newBuffer = ArrayPool<byte>.Shared.Rent(newSize);
            _headerBuffer.AsSpan(0, _totalHeaderReceived).CopyTo(newBuffer);
            ArrayPool<byte>.Shared.Return(_headerBuffer);
            _headerBuffer = newBuffer;
        }

        internal void ReceiveHeaderFragmentFromConnection(ref HeadersFrame headerFrame)
        {
            _exchange.Metrics.TotalReceived += headerFrame.BodyLength;
            _exchange.Metrics.ResponseHeaderLength += headerFrame.BodyLength;

            if (_responseHeadersComplete) {
                // This is a trailing HEADERS frame (after body data)
                ReceiveTrailerFragmentFromConnection(headerFrame.Data, headerFrame.EndHeaders);
                return;
            }

            if (_exchange.Metrics.ResponseHeaderStart == default)
                _exchange.Metrics.ResponseHeaderStart = ITimingProvider.Default.Instant();

            if (headerFrame.EndStream)
                _noBodyStream = true;

            ReceiveHeaderFragmentFromConnection(headerFrame.Data, headerFrame.EndHeaders);
        }

        internal void ReceiveHeaderFragmentFromConnection(ref ContinuationFrame continuationFrame)
        {
            _exchange.Metrics.TotalReceived += continuationFrame.BodyLength;
            _exchange.Metrics.ResponseHeaderLength += continuationFrame.BodyLength;

            if (_responseHeadersComplete) {
                ReceiveTrailerFragmentFromConnection(continuationFrame.Data, continuationFrame.EndHeaders);
                return;
            }

            ReceiveHeaderFragmentFromConnection(continuationFrame.Data, continuationFrame.EndHeaders);
        }

        private void ReceiveHeaderFragmentFromConnection(
            ReadOnlyMemory<byte> buffer,
            bool lastHeaderFragment)
        {
            EnsureHeaderBuffer(_totalHeaderReceived + buffer.Length);

            buffer.Span.CopyTo(_headerBuffer.AsSpan(_totalHeaderReceived));
            _totalHeaderReceived += buffer.Length;

            if (lastHeaderFragment) {
                _exchange.Metrics.ResponseHeaderEnd = ITimingProvider.Default.Instant();

                var charHeader = H2Helper.DecodeAndAllocate(Parent.Context.HeaderEncoder, _headerBuffer.AsSpan(0, _totalHeaderReceived));

                _exchange.Response.Header = new ResponseHeader(charHeader, true, false);

                if (_exchange.Response.Header.StatusCode == 103)
                {
                    _totalHeaderReceived -= buffer.Length;
                    return; // We wait for more header and ignore 103
                }

                FluxzyLogEvents.LogResponseHeaderReceived(Parent.Context.Logger, _exchange);

                if (DebugContext.InsertFluxzyMetricsOnResponseHeader) {
                    var headerName = "fluxzy-h2-debug";

                    var headerValue = $"connectionId = {Parent.Context.ConnectionId} " +
                                      $"- streamId = {StreamIdentifier} - ";

                    _exchange.Response.Header.AddExtraHeaderFieldToLocalConnection(
                        new HeaderField(headerName, headerValue));
                }

                _responseHeadersComplete = true;
                _totalHeaderReceived = 0; // Reset for possible trailer accumulation

                _headerReceived.TrySetResult();
            }
        }

        private void ReceiveTrailerFragmentFromConnection(
            ReadOnlyMemory<byte> buffer,
            bool lastHeaderFragment)
        {
            EnsureHeaderBuffer(_totalHeaderReceived + buffer.Length);

            buffer.Span.CopyTo(_headerBuffer.AsSpan(_totalHeaderReceived));
            _totalHeaderReceived += buffer.Length;

            if (lastHeaderFragment) {
                // Decode trailer fields directly (no HTTP/1.1 status line)
                var trailerFields = Parent.Context.HeaderEncoder.Decoder.DecodeTrailerFields(
                    _headerBuffer.AsSpan(0, _totalHeaderReceived));

                _exchange.Response.Trailers = trailerFields;
                
                // Trailers always signal end of stream — complete the body pipe and exchange
                if (_exchange.Metrics.ResponseBodyEnd == default)
                    _exchange.Metrics.ResponseBodyEnd = ITimingProvider.Default.Instant();

                try {
                    CompleteResponseBody();
                }
                catch {
                    // Pipe may already be completed
                }

                _exchange.ExchangeCompletionSource.TrySetResult(false);
                Parent.NotifyDispose(this);
            }
        }
        
        public async ValueTask ProcessResponse(CancellationToken cancellationToken, H2ConnectionPool cp,
            CancellationToken callerCancellationToken = default)
        {
            try {
                // Skip the wait only when the header is already in hand (deliver a response
                // that raced a late cancellation). Gating on !IsCancellationRequested would
                // instead let an already-cancelled token fall through with a null
                // Response.Header and leave this stream registered but undisposed — a silent
                // permit leak with no exception for the caller to release on (#634).
                if (!_responseHeadersComplete) {
                    var headerTimeout = Parent.Context.Setting.ResponseHeaderTimeout;

                    var headerTimeoutEnabled = headerTimeout > TimeSpan.Zero &&
                                               headerTimeout != Timeout.InfiniteTimeSpan;

                    if (!headerTimeoutEnabled) {
                        await _headerReceived.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                    }
                    else {
                        while (true) {
                            bool acquired;

                            try {
                                await _headerReceived.Task
                                                     .WaitAsync(headerTimeout, cancellationToken)
                                                     .ConfigureAwait(false);

                                acquired = true;
                            }
                            catch (TimeoutException) {
                                // A timeout that raced the signal must not discard an
                                // arrived response; the flag is written before the signal.
                                acquired = _responseHeadersComplete;
                            }

                            if (acquired)
                                break;

                            // The response wait runs concurrently with the request body
                            // upload (gRPC-style). The budget only counts once the request
                            // has been fully sent, matching the HTTP/1.1 semantics.
                            if (_exchange.Metrics.RequestBodySent == default)
                                continue;

                            ResetByCaller(H2ErrorCode.Cancel);

                            throw new ClientErrorException(0,
                                $"The remote server did not send a response header within " +
                                $"{(int) headerTimeout.TotalSeconds} seconds",
                                networkErrorCode: NetworkErrorCodes.ResponseHeaderTimeout);
                        }
                    }
                }
            }
            catch (OperationCanceledException) {
                if (_abandonedByGoAway) {
                    Parent.NotifyDispose(this);
                    throw new ConnectionCloseException(
                        "Stream abandoned after remote GOAWAY; request was not processed",
                        _abandonInnerCause);
                }

                // A reset right behind the response (RST after headers, as some
                // servers do) cancels the stream token while the signal is in
                // flight. Task.WaitAsync runs the cancellation callback inline but
                // the completion continuation queued, so cancellation can win
                // against an already-fired signal. SemaphoreSlim served the signal
                // first; keep that behavior by delivering the arrived response.
                if (!_responseHeadersComplete) {
                    if (callerCancellationToken.IsCancellationRequested) {
                        CancelByCaller();
                        Parent.NotifyDispose(this);

                        throw;
                    }

                    throw new ClientErrorException(1,
                        "The connection was interrupted before receiving response header",
                        networkErrorCode: NetworkErrorCodes.ProtocolError);
                }
            }
            catch (Exception) {
                Parent.NotifyDispose(this);

                throw;
            }

            var responseBodyStream = GetResponseBodyStream();
            var bodyIdleTimeout = Parent.Context.Setting.ResponseBodyIdleTimeout;

            if (!ReferenceEquals(responseBodyStream, Stream.Null)
                && bodyIdleTimeout > TimeSpan.Zero
                && bodyIdleTimeout != Timeout.InfiniteTimeSpan) {
                _exchange.Response.Body = new ReadIdleTimeoutStream(responseBodyStream, bodyIdleTimeout,
                    $"The remote server sent no response body byte for more than " +
                    $"{(int) bodyIdleTimeout.TotalSeconds} seconds",
                    AbandonAsBodyIdleTimeout);
            }
            else {
                _exchange.Response.Body = responseBodyStream;
            }

            if (_noBodyStream) {
                // This stream as no more body
                CompleteResponseBody();

                _exchange.ExchangeCompletionSource.TrySetResult(false);
                Parent.NotifyDispose(this);
            }
        }

        /// <summary>
        ///     Body idle timeout: reset the stream and unblock the parked pipe read.
        ///     Runs on a timer thread, so only thread-safe members are touched
        ///     (RST via the write channel, idempotent completion and dispose,
        ///     CancelPendingRead by contract).
        /// </summary>
        internal void AbandonAsBodyIdleTimeout()
        {
            ResetByCaller(H2ErrorCode.Cancel);

            _exchange.ExchangeCompletionSource.TrySetException(
                new ExchangeException("Response body idle timeout reached"));

            Volatile.Read(ref _pipeResponseBody)?.Reader.CancelPendingRead();

            Parent.NotifyDispose(this);
        }

        public void ReceiveBodyFragmentFromConnection(ReadOnlyMemory<byte> buffer, bool endStream)
        {
            if (_noBodyStream) {
                throw new InvalidOperationException("Receiving response body was not expected. " +
                                                    "Protocol error.");
            }

            _totalBodyReceived += buffer.Length;
            
            if (_firstBodyFragment) {
                _exchange.Metrics.ResponseBodyStart = ITimingProvider.Default.Instant();
                _firstBodyFragment = false;
            }

            OnDataConsumedByCaller(buffer.Length);

            if (endStream) {
                _exchange.Metrics.ResponseBodyEnd = ITimingProvider.Default.Instant();
            }

            _exchange.Metrics.TotalReceived += buffer.Length;

            var cancelled = false;
            var responseBodyPipe = GetResponseBodyPipe();

            try {
                responseBodyPipe.Writer.Write(buffer.Span);
                responseBodyPipe.Writer.FlushAsync().GetAwaiter().GetResult();
            }
            catch {
                cancelled = true;
            }
            
            var shouldEnd = endStream || cancelled;

            if (shouldEnd) {
                if (_exchange.Metrics.ResponseBodyEnd == default)
                    _exchange.Metrics.ResponseBodyEnd = ITimingProvider.Default.Instant();

                if (!cancelled)
                    CompleteResponseBody();
                
                _exchange.ExchangeCompletionSource.TrySetResult(false);

                // Give a chance for semaphores to released before disposed

                // await Task.Yield();
                Parent.NotifyDispose(this);
            }
        }

        private Stream GetResponseBodyStream()
        {
            lock (this) {
                if (_noBodyStream || (_responseBodyCompleted && _pipeResponseBody == null))
                    return Stream.Null;

                return GetResponseBodyPipe().Reader.AsStream();
            }
        }

        private Pipe GetResponseBodyPipe()
        {
            var pipe = Volatile.Read(ref _pipeResponseBody);

            if (pipe != null)
                return pipe;

            lock (this) {
                pipe = _pipeResponseBody;

                if (pipe != null)
                    return pipe;

                pipe = new Pipe(new PipeOptions(
                    pool: MemoryPool<byte>.Shared,
                    readerScheduler: PipeScheduler.ThreadPool,
                    writerScheduler: PipeScheduler.Inline,
                    pauseWriterThreshold: 0,
                    resumeWriterThreshold: 0,
                    minimumSegmentSize: 16384,
                    useSynchronizationContext: false));

                if (_responseBodyCompleted)
                    pipe.Writer.Complete();

                Volatile.Write(ref _pipeResponseBody, pipe);
                return pipe;
            }
        }

        private void CompleteResponseBody()
        {
            Pipe? pipe;

            lock (this) {
                if (_responseBodyCompleted)
                    return;

                _responseBodyCompleted = true;
                pipe = _pipeResponseBody;
            }

            pipe?.Writer.Complete();
        }

        internal void OnDataConsumedByCaller(int dataSize)
        {
            var windowUpdateValue = Parent.ShouldWindowUpdate(dataSize);

            if (windowUpdateValue > 0)

                //SendWindowUpdate(windowUpdateValue, StreamIdentifier);
                SendWindowUpdate(windowUpdateValue, 0);

            _totalSendOnStream += dataSize;

            if (_totalSendOnStream >= _streamWindowUpdateThreshold) {
                SendWindowUpdate(_totalSendOnStream, StreamIdentifier);
                _totalSendOnStream = 0;
            }
        }

        private void SendWindowUpdate(int windowSizeUpdateValue, int streamIdentifier)
        {
            var writeTask = new WriteTask(
                H2FrameType.WindowUpdate,
                streamIdentifier, StreamPriority,
                StreamDependency, Memory<byte>.Empty, windowSizeUpdateValue);

            Parent.Context.UpStreamChannel(ref writeTask);
        }

        public override string ToString()
        {
            return $"Stream Identifier : {StreamIdentifier}";
        }
    }
}
