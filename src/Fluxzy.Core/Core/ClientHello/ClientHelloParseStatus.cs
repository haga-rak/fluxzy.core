// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

namespace Fluxzy.Core.ClientHello
{
    internal enum ClientHelloParseStatus
    {
        /// <summary>
        ///     The message is a well-framed ClientHello.
        /// </summary>
        Success = 0,

        /// <summary>
        ///     The data seen so far is consistent with a ClientHello but ends before the message does.
        /// </summary>
        Incomplete,

        /// <summary>
        ///     The data is not a TLS handshake record, or the handshake message is not a ClientHello.
        /// </summary>
        NotClientHello,

        /// <summary>
        ///     A length field contradicts the data it describes.
        /// </summary>
        Malformed,

        /// <summary>
        ///     The message is larger than what the parser accepts to look at.
        /// </summary>
        TooLarge
    }
}
