// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

namespace Fluxzy.Core.ClientHello
{
    /// <summary>
    ///     When the ClientHello of a client has to be read, if at all. The values are ordered:
    ///     a later one covers the needs of the earlier ones.
    /// </summary>
    internal enum ClientHelloCaptureMode
    {
        /// <summary>
        ///     Nobody needs the ClientHello: it is not read.
        /// </summary>
        None = 0,

        /// <summary>
        ///     The fingerprint is needed from the first request on. The ClientHello is read once
        ///     it is decided that fluxzy terminates TLS, at the very place where the handshake
        ///     reads it: a connection that is tunneled blindly is not touched.
        /// </summary>
        InHandshake = 1,

        /// <summary>
        ///     The fingerprint is needed by rules evaluated at
        ///     <see cref="Fluxzy.Rules.FilterScope.OnAuthorityReceived" />, that is before it is
        ///     decided whether TLS is terminated. The ClientHello is read first, with a bounded
        ///     wait since the client may be speaking a protocol where the server talks first.
        /// </summary>
        BeforeAuthorityRules = 2
    }

    /// <summary>
    ///     Implemented by a filter or an action that reads
    ///     <see cref="ExchangeContext.ClientHello" />. The ClientHello is only collected while at
    ///     least one active rule holds such a filter or action.
    /// </summary>
    /// <remarks>
    ///     A filter cannot know when its rule runs. What it declares is a minimum: the rule
    ///     set raises it to <see cref="ClientHelloCaptureMode.BeforeAuthorityRules" /> when the
    ///     action of the rule runs on <see cref="Rules.FilterScope.OnAuthorityReceived" />.
    /// </remarks>
    internal interface IClientHelloConsumer
    {
        ClientHelloCaptureMode ClientHelloCapture { get; }
    }
}
