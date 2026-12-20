// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

namespace Fluxzy
{
    /// <summary>
    ///     What an exchange that presents the TLS fingerprint of its client to the remote
    ///     (<see cref="Rules.Actions.MirrorClientFingerprintAction" />) does with what the client
    ///     offers and fluxzy cannot negotiate: a cipher suite, a group, a signature algorithm,
    ///     an extension that commits the client to something.
    /// </summary>
    public enum FingerprintMirrorPolicy
    {
        /// <summary>
        ///     It is not offered. A handshake never fails because of the mirror, but the remote
        ///     may see another fingerprint than the one of the client. When the client sent no
        ///     ClientHello, the one of fluxzy is used.
        /// </summary>
        BestEffort = 0,

        /// <summary>
        ///     It is offered as the client did, so the remote sees the fingerprint of the client.
        ///     The exchange is answered with a 528 when the handshake fails because the server
        ///     built on something fluxzy cannot negotiate, or when there is no ClientHello to
        ///     mirror.
        /// </summary>
        Exact = 1
    }
}
