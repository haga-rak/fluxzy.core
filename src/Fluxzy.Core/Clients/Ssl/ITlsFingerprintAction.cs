// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

namespace Fluxzy.Clients.Ssl
{
    /// <summary>
    ///     Implemented by the actions that give a TLS fingerprint to the connection to the
    ///     remote. Such a connection goes through BouncyCastle, whatever
    ///     <see cref="FluxzySetting.UseBouncyCastle" /> says: a proxy with one of these actions
    ///     in its rules can use the two TLS engines.
    /// </summary>
    internal interface ITlsFingerprintAction
    {
    }
}
