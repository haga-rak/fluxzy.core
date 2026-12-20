// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using Fluxzy.Core.ClientHello;

namespace Fluxzy.Clients.Ssl.Mirror
{
    /// <summary>
    ///     A <see cref="ClientHelloMirror" /> applied to one upstream connection: it draws what a
    ///     client draws again at each connection (GREASE values, order of the extensions for a
    ///     client that shuffles them, GREASE encrypted_client_hello), then lays the extensions
    ///     out on the wire in the order of the client.
    ///     The TLS engine keeps the content of its own extensions (server name, key shares...);
    ///     this class decides which extensions are sent, and where.
    /// </summary>
    internal sealed class ClientHelloMirrorSession
    {
        private const int GreaseValueCount = 16;

        // RFC 7685: a ClientHello between 256 and 511 bytes is padded up to 512.
        private const int PaddingLowerBound = 0xFF;
        private const int PaddingTarget = 0x200;

        private const int ExtensionHeaderLength = 4;

        private static readonly byte[] SingleZero = { 0 };

        private readonly Entry[] _entries;

        public ClientHelloMirrorSession(ClientHelloMirror mirror, Random? random = null)
        {
            if (!mirror.IsAvailable)
                throw new ArgumentException("This mirror has nothing to send", nameof(mirror));

            random ??= Random.Shared;

            Mirror = mirror;
            CipherSuites = DrawCipherSuites(mirror.CipherSuites, random);
            _entries = DrawEntries(mirror, random);
        }

        public ClientHelloMirror Mirror { get; }

        /// <summary>
        ///     The cipher suites to offer, in order, with the GREASE value of this connection.
        /// </summary>
        public int[] CipherSuites { get; }

        /// <summary>
        ///     The extension types of this connection, in the order they are written.
        /// </summary>
        public IEnumerable<int> ExtensionTypes
        {
            get
            {
                foreach (var entry in _entries) {
                    yield return entry.Type;
                }
            }
        }

        /// <summary>
        ///     Turns the extensions an engine prepared into those of the mirror: removes the
        ///     ones the client did not send, adds the ones the engine does not write itself.
        /// </summary>
        public void Apply(IDictionary<int, byte[]> extensions)
        {
            var unknown = new List<int>();

            foreach (var type in extensions.Keys) {
                if (IndexOf(type) < 0)
                    unknown.Add(type);
            }

            foreach (var type in unknown) {
                extensions.Remove(type);
            }

            foreach (var entry in _entries) {
                if (entry.Payload != null)
                    extensions[entry.Type] = entry.Payload;
            }
        }

        /// <summary>
        ///     Writes the extension block of the ClientHello, length included.
        ///     An extension of the mirror that the engine left out is skipped. One the engine
        ///     added on its own, which a retry requested by the server does (cookie), goes last.
        ///     The content of an extension is the one of the mirror when it holds one, even if
        ///     the engine wrote its own in between.
        /// </summary>
        /// <param name="output">Where the ClientHello is being written</param>
        /// <param name="extensions">The extensions of the engine, after <see cref="Apply" /></param>
        /// <param name="precedingLength">
        ///     The length of the handshake message written so far, header included
        /// </param>
        public void WriteExtensions(Stream output, IDictionary<int, byte[]> extensions, int precedingLength)
        {
            var hasPadding = false;
            var length = 0;

            foreach (var entry in _entries) {
                if (entry.Kind == MirroredExtensionKind.Padding)
                    hasPadding = true;
                else if (extensions.TryGetValue(entry.Type, out var payload))
                    length += ExtensionHeaderLength + (entry.Payload ?? payload).Length;
            }

            foreach (var extension in extensions) {
                if (IndexOf(extension.Key) < 0)
                    length += ExtensionHeaderLength + extension.Value.Length;
            }

            var padding = hasPadding
                ? new byte[GetPaddingLength(precedingLength + 2 + length)]
                : null;

            if (padding != null)
                length += ExtensionHeaderLength + padding.Length;

            if (length > ushort.MaxValue)
                throw new IOException("The extensions of the ClientHello exceed 65535 bytes");

            WriteUInt16(output, length);

            foreach (var entry in _entries) {
                if (entry.Kind == MirroredExtensionKind.Padding)
                    WriteExtension(output, entry.Type, padding!);
                else if (extensions.TryGetValue(entry.Type, out var payload))
                    WriteExtension(output, entry.Type, entry.Payload ?? payload);
            }

            foreach (var extension in extensions) {
                if (IndexOf(extension.Key) < 0)
                    WriteExtension(output, extension.Key, extension.Value);
            }
        }

        /// <summary>
        ///     The size of the padding for a ClientHello of <paramref name="unpaddedLength" />
        ///     bytes, as browsers compute it. The extension is part of the fingerprint, so it is
        ///     kept, at its smallest, when the ClientHello needs no padding.
        /// </summary>
        internal static int GetPaddingLength(int unpaddedLength)
        {
            if (unpaddedLength <= PaddingLowerBound || unpaddedLength >= PaddingTarget)
                return 1;

            var missing = PaddingTarget - unpaddedLength;

            return missing > ExtensionHeaderLength ? missing - ExtensionHeaderLength : 1;
        }

        private static int[] DrawCipherSuites(ushort[] cipherSuites, Random random)
        {
            var grease = GreaseValue(random.Next(GreaseValueCount));
            var result = new int[cipherSuites.Length];

            for (var i = 0; i < result.Length; i++) {
                result[i] = cipherSuites[i] == TlsExtensionTypes.NormalizedGrease ? grease : cipherSuites[i];
            }

            return result;
        }

        private static Entry[] DrawEntries(ClientHelloMirror mirror, Random random)
        {
            var extensions = mirror.Extensions;
            var result = new Entry[extensions.Length];

            // Two GREASE extensions cannot share a type: walk the sixteen values from a random one.
            var greaseIndex = random.Next(GreaseValueCount);
            var greaseCount = 0;

            for (var i = 0; i < extensions.Length; i++) {
                var extension = extensions[i];

                switch (extension.Kind) {
                    case MirroredExtensionKind.Grease:
                        // The first one is empty and the following ones hold a single byte, as
                        // the clients that send GREASE do.
                        result[i] = new Entry(GreaseValue(greaseIndex++ % GreaseValueCount), extension.Kind,
                            greaseCount++ == 0 ? Array.Empty<byte>() : SingleZero);

                        break;

                    case MirroredExtensionKind.EncryptedClientHello:
                        result[i] = new Entry(extension.Type, extension.Kind,
                            CreateGreaseEncryptedClientHello(random));

                        break;

                    case MirroredExtensionKind.Fixed:
                        result[i] = new Entry(extension.Type, extension.Kind, extension.Payload);

                        break;

                    default:
                        result[i] = new Entry(extension.Type, extension.Kind, null);

                        break;
                }
            }

            if (mirror.ShufflesExtensions)
                Shuffle(result, random);

            return result;
        }

        /// <summary>
        ///     Reorders the extensions as a shuffling client does: GREASE and padding keep their
        ///     place, the others are permuted.
        /// </summary>
        private static void Shuffle(Entry[] entries, Random random)
        {
            var movable = new List<int>(entries.Length);

            for (var i = 0; i < entries.Length; i++) {
                if (entries[i].Kind is not (MirroredExtensionKind.Grease or MirroredExtensionKind.Padding))
                    movable.Add(i);
            }

            for (var i = movable.Count - 1; i > 0; i--) {
                var j = random.Next(i + 1);

                (entries[movable[i]], entries[movable[j]]) = (entries[movable[j]], entries[movable[i]]);
            }
        }

        /// <summary>
        ///     What a client sends when it supports ECH and has no configuration for the server:
        ///     random bytes shaped like a real offer (draft-ietf-tls-esni, GREASE ECH).
        /// </summary>
        private static byte[] CreateGreaseEncryptedClientHello(Random random)
        {
            const int encapsulatedKeyLength = 32;

            var payloadLength = 144 + 32 * random.Next(4);
            var result = new byte[1 + 2 + 2 + 1 + 2 + encapsulatedKeyLength + 2 + payloadLength];

            random.NextBytes(result);

            result[0] = 0; // outer ClientHello
            result[1] = 0;
            result[2] = 1; // HKDF-SHA256
            result[3] = 0;
            result[4] = 1; // AES-128-GCM
            // result[5]: config id, left random
            result[6] = 0;
            result[7] = encapsulatedKeyLength;
            result[8 + encapsulatedKeyLength] = (byte) (payloadLength >> 8);
            result[9 + encapsulatedKeyLength] = (byte) payloadLength;

            return result;
        }

        private static int GreaseValue(int index)
        {
            return 0x0A0A + index * 0x1010;
        }

        private int IndexOf(int type)
        {
            for (var i = 0; i < _entries.Length; i++) {
                if (_entries[i].Type == type)
                    return i;
            }

            return -1;
        }

        private static void WriteExtension(Stream output, int type, byte[] payload)
        {
            WriteUInt16(output, type);
            WriteUInt16(output, payload.Length);
            output.Write(payload, 0, payload.Length);
        }

        private static void WriteUInt16(Stream output, int value)
        {
            output.WriteByte((byte) (value >> 8));
            output.WriteByte((byte) value);
        }

        private readonly struct Entry
        {
            public Entry(int type, MirroredExtensionKind kind, byte[]? payload)
            {
                Type = type;
                Kind = kind;
                Payload = payload;
            }

            public int Type { get; }

            public MirroredExtensionKind Kind { get; }

            /// <summary>
            ///     Null when the engine writes the payload, or for padding.
            /// </summary>
            public byte[]? Payload { get; }
        }
    }
}
