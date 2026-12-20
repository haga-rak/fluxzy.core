// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

namespace Fluxzy.Clients.Ssl.Mirror
{
    /// <summary>
    ///     How a TLS engine copes with an extension whose payload is replayed as the client
    ///     sent it.
    /// </summary>
    internal enum TlsExtensionSupport
    {
        /// <summary>
        ///     Not an extension the engine was checked against. Most extensions are hints that
        ///     a client may ignore the answer to, so it is replayed.
        /// </summary>
        Unknown = 0,

        /// <summary>
        ///     The engine copes with any answer a server gives.
        /// </summary>
        Supported = 1,

        /// <summary>
        ///     Offering it commits the client to something the engine does not do.
        /// </summary>
        Unsupported = 2
    }

    /// <summary>
    ///     What a TLS engine can carry through to the end of a handshake. Offering something the
    ///     engine cannot honour makes the handshake fail as soon as the server picks it.
    ///     Values are those of the wire. GREASE values never reach these methods.
    /// </summary>
    internal interface ITlsEngineCapabilities
    {
        /// <summary>
        ///     The algorithms the engine can read a compressed certificate with (RFC 8879), the
        ///     one it prefers first.
        /// </summary>
        ushort[] CertificateCompressionAlgorithms { get; }

        bool SupportsVersion(ushort version);

        bool SupportsCipherSuite(ushort cipherSuite);

        bool SupportsGroup(ushort group);

        bool SupportsSignatureScheme(ushort signatureScheme);

        TlsExtensionSupport GetExtensionSupport(ushort type);
    }
}
