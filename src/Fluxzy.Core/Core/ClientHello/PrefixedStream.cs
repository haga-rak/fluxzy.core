// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Fluxzy.Core.ClientHello
{
    /// <summary>
    ///     Gives back the bytes that were read ahead from a stream, then reads from that stream
    ///     directly. Writes always go to the stream.
    ///     The prefix lives in a buffer rented from <see cref="ArrayPool{T}.Shared" />, which this
    ///     instance owns and returns once the prefix is consumed or the stream disposed.
    ///     Disposing this stream disposes the inner one.
    /// </summary>
    internal sealed class PrefixedStream : Stream
    {
        private readonly Stream _inner;
        private byte[]? _prefix;
        private int _offset;
        private int _remaining;

        /// <param name="inner">The stream the prefix was read from.</param>
        /// <param name="rentedPrefix">A buffer rented from the shared pool.</param>
        /// <param name="length">How many bytes of the buffer are to be given back.</param>
        public PrefixedStream(Stream inner, byte[] rentedPrefix, int length)
        {
            if (length < 0 || length > rentedPrefix.Length)
                throw new ArgumentOutOfRangeException(nameof(length));

            _inner = inner;
            _prefix = rentedPrefix;
            _remaining = length;

            if (length == 0)
                ReleasePrefix();
        }

        public override bool CanRead => _inner.CanRead;

        public override bool CanSeek => false;

        public override bool CanWrite => _inner.CanWrite;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return Read(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer)
        {
            return _prefix != null ? ReadPrefix(buffer) : _inner.Read(buffer);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return _prefix != null
                ? Task.FromResult(ReadPrefix(buffer.AsSpan(offset, count)))
                : _inner.ReadAsync(buffer, offset, count, cancellationToken);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            return _prefix != null
                ? new ValueTask<int>(ReadPrefix(buffer.Span))
                : _inner.ReadAsync(buffer, cancellationToken);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            _inner.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            _inner.Write(buffer);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return _inner.WriteAsync(buffer, offset, count, cancellationToken);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            return _inner.WriteAsync(buffer, cancellationToken);
        }

        public override void Flush()
        {
            _inner.Flush();
        }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            return _inner.FlushAsync(cancellationToken);
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) {
                ReleasePrefix();
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            ReleasePrefix();
            await _inner.DisposeAsync().ConfigureAwait(false);
            await base.DisposeAsync().ConfigureAwait(false);
        }

        private int ReadPrefix(Span<byte> buffer)
        {
            // A read into an empty buffer asks whether data is available: it is.
            var count = Math.Min(buffer.Length, _remaining);

            _prefix.AsSpan(_offset, count).CopyTo(buffer);
            _offset += count;
            _remaining -= count;

            if (_remaining == 0)
                ReleasePrefix();

            return count;
        }

        private void ReleasePrefix()
        {
            var prefix = Interlocked.Exchange(ref _prefix, null);

            if (prefix != null)
                ArrayPool<byte>.Shared.Return(prefix);
        }
    }
}
