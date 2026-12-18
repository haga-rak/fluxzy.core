// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers;
using System.Threading;

namespace Fluxzy.Core.ClientHello
{
    /// <summary>
    ///     Gives a single <see cref="TlsClientHelloFingerprint" /> instance to every ClientHello
    ///     that has the same canonical form, so that a client opening many connections costs one
    ///     lookup per connection and no allocation.
    ///     The cache never evicts. Once <see cref="Capacity" /> distinct fingerprints are held,
    ///     a new one is returned without being kept: it is correct, only not shared.
    ///     Reads take no lock.
    /// </summary>
    internal sealed class ClientHelloFingerprintCache
    {
        public const int DefaultCapacity = 1024;

        private readonly Node?[] _buckets;
        private readonly int _bucketMask;
        private int _count;

        public ClientHelloFingerprintCache(int capacity = DefaultCapacity)
        {
            if (capacity < 0)
                throw new ArgumentOutOfRangeException(nameof(capacity));

            Capacity = capacity;

            var bucketCount = 16;

            while (bucketCount < capacity * 2 && bucketCount < 1 << 20) {
                bucketCount <<= 1;
            }

            _buckets = new Node?[bucketCount];
            _bucketMask = bucketCount - 1;
        }

        public int Capacity { get; }

        public int Count => Volatile.Read(ref _count);

        /// <summary>
        ///     Returns the fingerprint of a ClientHello that was parsed with success.
        /// </summary>
        public TlsClientHelloFingerprint GetOrAdd(in ClientHelloView view)
        {
            // A pooled buffer rather than the stack: it is not cleared before use, which costs
            // more than the lookup itself for a buffer of that size.
            var scratch = ArrayPool<byte>.Shared.Rent(ClientHelloCanonicalForm.GetMaxLength(view));

            try {
                return GetOrAdd(view, scratch);
            }
            finally {
                ArrayPool<byte>.Shared.Return(scratch);
            }
        }

        private TlsClientHelloFingerprint GetOrAdd(in ClientHelloView view, Span<byte> scratch)
        {
            if (!ClientHelloCanonicalForm.TryWrite(view, scratch, out var written))
                return TlsClientHelloFingerprint.Create(view);

            ReadOnlySpan<byte> canonical = scratch.Slice(0, written);

            var hashCode = new HashCode();
            hashCode.AddBytes(canonical);
            var hash = hashCode.ToHashCode();

            ref var bucket = ref _buckets[hash & _bucketMask];

            Node? created = null;

            while (true) {
                var head = Volatile.Read(ref bucket);

                for (var node = head; node != null; node = node.Next) {
                    if (node.Hash != hash || !canonical.SequenceEqual(node.Canonical))
                        continue;

                    if (!node.Fingerprint.ExtensionOrderVaries && !node.Fingerprint.HasSameExtensionOrder(view))
                        node.Fingerprint.MarkExtensionOrderVaries();

                    return node.Fingerprint;
                }

                created ??= new Node(hash, canonical.ToArray(), TlsClientHelloFingerprint.Create(view));

                if (Volatile.Read(ref _count) >= Capacity)
                    return created.Fingerprint;

                created.Next = head;

                if (Interlocked.CompareExchange(ref bucket, created, head) != head)
                    continue; // Another thread changed this bucket: look again, it may hold our entry.

                Interlocked.Increment(ref _count);

                return created.Fingerprint;
            }
        }

        private sealed class Node
        {
            public Node(int hash, byte[] canonical, TlsClientHelloFingerprint fingerprint)
            {
                Hash = hash;
                Canonical = canonical;
                Fingerprint = fingerprint;
            }

            public int Hash { get; }

            public byte[] Canonical { get; }

            public TlsClientHelloFingerprint Fingerprint { get; }

            public Node? Next { get; set; }
        }
    }
}
