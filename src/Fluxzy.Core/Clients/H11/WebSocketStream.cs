// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;

namespace Fluxzy.Clients.H11
{
    /// <summary>
    ///     A websocket reading stream
    /// </summary>
    public class WebSocketStream : Stream
    {
        // 2 bytes, 8 bytes of extended payload length and 4 bytes of masking key
        private const int MaxFrameHeaderLength = 14;

        private readonly Stream _innerStream;
        private readonly int _maxBufferedWsMessage = 1024;
        private readonly Action<WsMessage> _onMessage;
        private readonly Func<int, Stream> _outStream;
        private readonly Pipe _pipe;
        private readonly Task _runningTask;
        private readonly ITimingProvider _timingProvider;

        // Set when the capture loop stopped on an error. What is read is then no longer
        // copied to the pipe, as nothing reads it anymore.
        private volatile bool _captureStopped;

        private WsMessage? _current;

        // private WsMessage? _currentMessage;
        private int _messageCounter;

        public WebSocketStream(
            Stream innerStream, ITimingProvider timingProvider, CancellationToken token,
            Action<WsMessage> onMessage, Func<int, Stream> outStream)
        {
            _innerStream = innerStream;
            _timingProvider = timingProvider;
            // token is kept on the constructor for API compatibility but intentionally
            // not propagated to the internal pipe loop: InitRead must drain via
            // _pipe.Writer.Complete() (called from Dispose) so a Sent frame buffered
            // just before disposal isn't lost when the proxy halt token races ahead.
            _ = token;
            _onMessage = onMessage;
            _outStream = outStream;
            _pipe = new Pipe();
            _runningTask = InitRead();
        }

        public override bool CanRead => _innerStream.CanRead;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new InvalidOperationException("Stream is non seekable");

        public override long Position { get; set; }

        private async Task InitRead()
        {
            try {
                await CaptureLoop().ConfigureAwait(false);
            }
            catch (Exception) {
                // The capture is a copy of what goes through this stream. When it fails, for
                // instance because a message content file cannot be created, the following
                // frames cannot be parsed anymore, so it stops. The stream itself must keep
                // working: completing the reader releases a read waiting on a full pipe.
                _captureStopped = true;
                await _pipe.Reader.CompleteAsync().ConfigureAwait(false);
            }
        }

        private void Notify(WsMessage message)
        {
            try {
                _onMessage(message);
            }
            catch (Exception) {
                // A message that could not be reported must not end the capture of the
                // following ones.
            }
        }

        private async Task CaptureLoop()
        {
            while (true) {
                if (!_pipe.Reader.TryRead(out var readResult))
                    readResult = await _pipe.Reader.ReadAsync().ConfigureAwait(false);

                if (readResult.IsCanceled)
                    return;

                var buffer = readResult.Buffer;
                var headerLength = -1;

                WsFrame wsFrame = default;

                if ((headerLength = TryReadWsFrameHeader(ref buffer, ref wsFrame)) < 0) {
                    // Not enough data to complete the header — wait for more. Everything is
                    // marked as examined, otherwise the next read returns the same bytes at once
                    // and the loop spins without ever waiting for the rest of the header.
                    _pipe.Reader.AdvanceTo(buffer.Start, buffer.End);

                    // Writer has finished and the residual bytes can't form a header,
                    // so no more frames are coming. Drain done.
                    if (readResult.IsCompleted)
                        return;

                    continue;
                }

                _pipe.Reader.AdvanceTo(buffer.GetPosition(headerLength));

                if (wsFrame.OpCode >= (WsOpCode) 8) {
                    // Control frame

                    var immediateMessage = new WsMessage(++_messageCounter);
                    wsFrame.FinalFragment = true;

                    await immediateMessage.AddFrame(wsFrame, _maxBufferedWsMessage, _pipe.Reader, _outStream, CancellationToken.None)
                                          .ConfigureAwait(false);
                    immediateMessage.MessageEnd = _timingProvider.Instant();
                    Notify(immediateMessage);

                    continue;
                }

                _current ??= new WsMessage(++_messageCounter) {
                    MessageStart = _timingProvider.Instant()
                };

                await _current
                    .AddFrame(wsFrame, _maxBufferedWsMessage,
                        _pipe.Reader, _outStream, CancellationToken.None).ConfigureAwait(false);

                if (wsFrame.FinalFragment) {
                    _current.MessageEnd = _timingProvider.Instant();
                    Notify(_current);
                    _current = null;
                }
            }
        }

        private int TryReadWsFrameHeader(ref ReadOnlySequence<byte> sequence, ref WsFrame wsFrame)
        {
            if (sequence.Length < 2)
                return -1;

            // A header may be split across several segments of the pipe, so it is read from
            // a copy of the first bytes of the sequence and never from its first segment only.
            Span<byte> headerBytes = stackalloc byte[MaxFrameHeaderLength];
            var available = (int) Math.Min(sequence.Length, MaxFrameHeaderLength);

            sequence.Slice(0, available).CopyTo(headerBytes);

            ReadOnlySpan<byte> buffer = headerBytes.Slice(0, available);

            wsFrame.FinalFragment = (buffer[0] & 0x80) > 0;

            wsFrame.OpCode = (WsOpCode) (buffer[0] & 0xF);

            var byteIndex = 1;

            var maskedPayload = (buffer[byteIndex] & 0x80) > 0;
            var payloadIndicator = (byte) (buffer[byteIndex] & 0X7f);

            if (payloadIndicator < 126) {
                wsFrame.PayloadLength = payloadIndicator;
                byteIndex++;
            }
            else {
                byteIndex++;
                var startBuffer = buffer.Slice(byteIndex);

                if (payloadIndicator == 126) {
                    if (startBuffer.Length < 2)
                        return -1; // Not enough data 

                    wsFrame.PayloadLength = BinaryPrimitives.ReadUInt16BigEndian(startBuffer);
                    byteIndex += 2;
                }
                else {
                    if (startBuffer.Length < 8)
                        return -1; // Not enough data

                    wsFrame.PayloadLength = BinaryPrimitives.ReadInt64BigEndian(startBuffer);
                    byteIndex += 8;
                }
            }

            if (maskedPayload) {
                var startBuffer = buffer.Slice(byteIndex);

                if (startBuffer.Length < 4)
                    return -1;

                wsFrame.MaskedPayload = BinaryPrimitives.ReadUInt32BigEndian(startBuffer);
                byteIndex += 4;
            }

            // Reading the buffer 

            return byteIndex;
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var readCount = _innerStream.Read(buffer, offset, count);

            if (!_captureStopped)
                _pipe.Writer.Write(new ReadOnlySpan<byte>(buffer).Slice(offset, readCount));

            return readCount;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = new())
        {
            var read = await _innerStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);

            if (_captureStopped)
                return read;

            _pipe.Writer.Write(buffer.Span.Slice(0, read));
            await _pipe.Writer.FlushAsync(cancellationToken).ConfigureAwait(false);

            return read;
        }

        public override async Task<int> ReadAsync(
            byte[] buffer, int offset, int count,
            CancellationToken cancellationToken)
        {
            return await ReadAsync(new Memory<byte>(buffer, offset, count), cancellationToken).ConfigureAwait(false);
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new InvalidOperationException("Stream is non seekable");
        }

        public override void SetLength(long value)
        {
            throw new InvalidOperationException("Stream is non seekable");
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new InvalidOperationException("Stream is non seekable");
        }

        protected override void Dispose(bool disposing)
        {
            _innerStream.Dispose();
            _pipe.Writer.Complete();
        }

        public override async ValueTask DisposeAsync()
        {
            await _innerStream.DisposeAsync().ConfigureAwait(false);
            Dispose(true);
            await _runningTask.ConfigureAwait(false);
        }
    }
}
