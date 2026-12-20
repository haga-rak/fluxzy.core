// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Core;
using Fluxzy.Core.Breakpoints;
using Fluxzy.Core.ClientHello;
using Fluxzy.Rules;
using Fluxzy.Rules.Filters;
using Action = Fluxzy.Rules.Action;

namespace Fluxzy.Tests.UnitTests.ClientHello
{
    /// <summary>
    ///     An action that records the fingerprint it finds on the exchange context, and declares
    ///     the capture mode it is given.
    /// </summary>
    internal sealed class ClientHelloProbeAction : Action, IClientHelloConsumer
    {
        private readonly FilterScope _scope;

        public ClientHelloProbeAction(
            ClientHelloCaptureMode capture, FilterScope scope = FilterScope.RequestHeaderReceivedFromClient)
        {
            ClientHelloCapture = capture;
            _scope = scope;
        }

        public ClientHelloCaptureMode ClientHelloCapture { get; }

        /// <summary>
        ///     One entry per run of the action, null when the context held no fingerprint.
        /// </summary>
        public ConcurrentQueue<TlsClientHelloFingerprint?> Seen { get; } = new();

        public override FilterScope ActionScope => _scope;

        public override string DefaultDescription => "Records the ClientHello fingerprint";

        public override ValueTask InternalAlter(
            ExchangeContext context, Exchange? exchange, Connection? connection, FilterScope scope,
            BreakPointManager breakPointManager)
        {
            Seen.Enqueue(context.ClientHello);

            return default;
        }
    }

    /// <summary>
    ///     A filter that declares a capture mode and matches when the context holds a fingerprint.
    /// </summary>
    internal sealed class ClientHelloProbeFilter : Filter, IClientHelloConsumer
    {
        public ClientHelloProbeFilter(ClientHelloCaptureMode capture)
        {
            ClientHelloCapture = capture;
        }

        public ClientHelloCaptureMode ClientHelloCapture { get; }

        public override FilterScope FilterScope => FilterScope.OnAuthorityReceived;

        protected override bool InternalApply(
            ExchangeContext? exchangeContext, IAuthority authority, IExchange? exchange,
            IFilteringContext? filteringContext)
        {
            return exchangeContext?.ClientHello != null;
        }

        public override IEnumerable<FilterExample> GetExamples()
        {
            yield break;
        }
    }

    /// <summary>
    ///     Records what a client writes, and lets a test change how its first TLS record is sent.
    /// </summary>
    internal sealed class RecordingStream : Stream
    {
        private readonly Stream _inner;
        private readonly Func<Stream, byte[], CancellationToken, Task>? _sendClientHello;
        private readonly List<byte[]> _writes = new();

        /// <param name="inner"></param>
        /// <param name="sendClientHello">
        ///     When set, called in place of the write that carries the ClientHello, with the stream
        ///     to the server and the bytes of that write.
        /// </param>
        public RecordingStream(Stream inner, Func<Stream, byte[], CancellationToken, Task>? sendClientHello = null)
        {
            _inner = inner;
            _sendClientHello = sendClientHello;
        }

        /// <summary>
        ///     The write that carries the ClientHello, as the client produced it.
        /// </summary>
        public byte[]? ClientHello
        {
            get
            {
                lock (_writes) {
                    return _writes.FirstOrDefault(IsClientHello);
                }
            }
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        private static bool IsClientHello(byte[] write)
        {
            return write.Length > 6 && write[0] == 0x16 && write[1] == 0x03 && write[5] == 0x01;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            return _inner.ReadAsync(buffer, cancellationToken);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return _inner.ReadAsync(buffer, offset, count, cancellationToken);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return _inner.Read(buffer, offset, count);
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var write = buffer.ToArray();
            bool first;

            lock (_writes) {
                first = IsClientHello(write) && !_writes.Any(IsClientHello);
                _writes.Add(write);
            }

            if (first && _sendClientHello != null) {
                await _sendClientHello(_inner, write, cancellationToken);

                return;
            }

            await _inner.WriteAsync(buffer, cancellationToken);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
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
            if (disposing)
                _inner.Dispose();

            base.Dispose(disposing);
        }
    }
}
