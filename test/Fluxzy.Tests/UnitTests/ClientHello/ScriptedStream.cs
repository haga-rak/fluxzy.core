// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Fluxzy.Tests.UnitTests.ClientHello
{
    internal enum ScriptedStreamEnd
    {
        /// <summary>The client closes the connection.</summary>
        EndOfStream,

        /// <summary>The client stays silent, as when it waits for the server.</summary>
        Silence,

        /// <summary>The connection breaks.</summary>
        Error
    }

    /// <summary>
    ///     A client that sends given chunks, one per read at most, then ends in a given way.
    ///     What is written to it is recorded.
    /// </summary>
    internal sealed class ScriptedStream : Stream
    {
        private readonly Queue<ArraySegment<byte>> _chunks;
        private readonly ScriptedStreamEnd _end;

        public ScriptedStream(ScriptedStreamEnd end, params byte[][] chunks)
        {
            _end = end;
            _chunks = new Queue<ArraySegment<byte>>(chunks.Where(c => c.Length > 0).Select(c => new ArraySegment<byte>(c)));
        }

        /// <summary>
        ///     A client that sends <paramref name="data" /> in pieces of <paramref name="chunkLength" /> bytes.
        /// </summary>
        public static ScriptedStream InChunksOf(int chunkLength, byte[] data, ScriptedStreamEnd end = ScriptedStreamEnd.EndOfStream)
        {
            return new ScriptedStream(end, data.Chunk(chunkLength).ToArray());
        }

        public MemoryStream Written { get; } = new();

        /// <summary>
        ///     How many reads found nothing left to deliver.
        /// </summary>
        public int ReadsPastTheScript { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (buffer.Length == 0)
                return 0;

            if (_chunks.Count > 0) {
                var chunk = _chunks.Dequeue();
                var count = Math.Min(chunk.Count, buffer.Length);

                chunk.AsSpan(0, count).CopyTo(buffer.Span);

                if (count < chunk.Count) {
                    // Put back what did not fit, ahead of the following chunks.
                    var rest = new[] { chunk.Slice(count) }.Concat(_chunks).ToArray();

                    _chunks.Clear();

                    foreach (var item in rest) {
                        _chunks.Enqueue(item);
                    }
                }

                return count;
            }

            ReadsPastTheScript++;

            switch (_end) {
                case ScriptedStreamEnd.Silence:
                    await Task.Delay(Timeout.Infinite, cancellationToken);

                    return 0;

                case ScriptedStreamEnd.Error:
                    throw new IOException("Connection reset by the test");

                default:
                    return 0;
            }
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Written.Write(buffer, offset, count);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }
    }
}
