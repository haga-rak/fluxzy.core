// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;

namespace Fluxzy.Clients.Ssl.Mirror
{
    /// <summary>
    ///     Where the payload of a mirrored extension comes from.
    /// </summary>
    internal enum MirroredExtensionKind : byte
    {
        /// <summary>
        ///     The same bytes on every connection, held by the mirror.
        /// </summary>
        Fixed = 0,

        /// <summary>
        ///     Written by the TLS engine from the lists of the mirror, or from the connection
        ///     (server name, key shares). Absent when the engine has nothing to put in it.
        /// </summary>
        Engine = 1,

        /// <summary>
        ///     A GREASE extension (RFC 8701): its type is drawn for each connection.
        /// </summary>
        Grease = 2,

        /// <summary>
        ///     Padding (RFC 7685), sized from the ClientHello it ends up in.
        /// </summary>
        Padding = 3,

        /// <summary>
        ///     A GREASE encrypted_client_hello, random for each connection.
        /// </summary>
        EncryptedClientHello = 4
    }

    internal readonly struct MirroredExtension
    {
        public MirroredExtension(ushort type, MirroredExtensionKind kind, byte[]? payload = null)
        {
            Type = type;
            Kind = kind;
            Payload = payload ?? Array.Empty<byte>();
        }

        public ushort Type { get; }

        public MirroredExtensionKind Kind { get; }

        /// <summary>
        ///     Only meaningful for <see cref="MirroredExtensionKind.Fixed" />.
        /// </summary>
        public byte[] Payload { get; }
    }
}
