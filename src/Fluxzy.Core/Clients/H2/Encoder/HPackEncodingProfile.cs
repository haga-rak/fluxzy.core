// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Concurrent;
using System.Threading;
using Fluxzy.Clients.H2.Encoder.Utils;

namespace Fluxzy.Clients.H2.Encoder
{
    /// <summary>
    ///     What an HPACK encoder does with a literal header field (RFC 7541, 6.2).
    /// </summary>
    internal enum HPackIndexing : byte
    {
        /// <summary>
        ///     The field is added to the dynamic table.
        /// </summary>
        Incremental = 0,

        /// <summary>
        ///     The field is not added to the dynamic table.
        /// </summary>
        None = 1,

        /// <summary>
        ///     The field is not added to the dynamic table, and an intermediary must not add it
        ///     to its own.
        /// </summary>
        Never = 2
    }

    /// <summary>
    ///     When an HPACK encoder writes a string with the Huffman code (RFC 7541, 5.2).
    /// </summary>
    internal enum HPackHuffman : byte
    {
        WhenShorter = 0,

        /// <summary>
        ///     Also when the Huffman code takes as many bytes as the string.
        /// </summary>
        WhenNotLonger = 1,

        Always = 2,

        Never = 3
    }

    /// <summary>
    ///     How one HTTP/2 client compresses its header fields, learned from the header blocks
    ///     it sends, so that the requests fluxzy sends for it are compressed as the client
    ///     compresses them: what it adds to the dynamic table, name by name, when it uses the
    ///     Huffman code, and which entry it takes a name from.
    ///     One thread writes, the one that reads the frames of the client, and the connections
    ///     to the remotes read.
    /// </summary>
    internal sealed class HPackEncodingProfile
    {
        /// <summary>
        ///     A browser sends a few dozen names. Beyond this count a new name is not learned.
        /// </summary>
        internal const int MaxNameCount = 512;

        private readonly ConcurrentDictionary<ReadOnlyMemory<char>, HPackIndexing> _names =
            new(SpanCharactersIgnoreCaseComparer.Default);

        private int _count;
        private volatile HPackHuffman _huffman;
        private volatile bool _refersToLastName;

        public int Count => Volatile.Read(ref _count);

        public HPackHuffman Huffman => _huffman;

        /// <summary>
        ///     Among the entries that hold a name, a literal field refers to the first one, the
        ///     static table before the dynamic one, as Chromium does. True when the client
        ///     refers to the last one instead, as Firefox does: the oldest of the dynamic table,
        ///     and the last of the static table when the dynamic one does not hold the name.
        /// </summary>
        public bool RefersToLastName => _refersToLastName;

        /// <summary>
        ///     Records how the client wrote a string.
        /// </summary>
        /// <param name="huffman">True when it used the Huffman code</param>
        /// <param name="length">The length of the string</param>
        /// <param name="huffmanLength">The length of its Huffman code</param>
        public void ObserveString(bool huffman, int length, int huffmanLength)
        {
            var current = _huffman;
            HPackHuffman next;

            if (huffman) {
                next = huffmanLength > length ? HPackHuffman.Always
                    : huffmanLength == length && current != HPackHuffman.Always ? HPackHuffman.WhenNotLonger
                    : current == HPackHuffman.Never ? HPackHuffman.WhenShorter
                    : current;
            }
            else {
                next = huffmanLength < length ? HPackHuffman.Never
                    : huffmanLength == length && current != HPackHuffman.Never ? HPackHuffman.WhenShorter
                    : current == HPackHuffman.Always ? HPackHuffman.WhenNotLonger
                    : current;
            }

            if (next != current)
                _huffman = next;
        }

        /// <summary>
        ///     Records that the client took the name of a literal field from an entry while an
        ///     entry before it holds the same name.
        /// </summary>
        public void ObserveLastNameReference()
        {
            if (!_refersToLastName)
                _refersToLastName = true;
        }

        /// <summary>
        ///     Records what the client did with a literal field of this name. The last
        ///     observation of a name is the one that is kept.
        /// </summary>
        /// <param name="name">Kept as it is: it must not change afterwards</param>
        /// <param name="indexing"></param>
        public void Observe(ReadOnlyMemory<char> name, HPackIndexing indexing)
        {
            if (_names.TryGetValue(name, out var current)) {
                if (current != indexing)
                    _names[name] = indexing;

                return;
            }

            if (_count >= MaxNameCount)
                return;

            if (_names.TryAdd(name, indexing))
                Interlocked.Increment(ref _count);
        }

        public bool TryGet(ReadOnlyMemory<char> name, out HPackIndexing indexing)
        {
            return _names.TryGetValue(name, out indexing);
        }
    }
}
