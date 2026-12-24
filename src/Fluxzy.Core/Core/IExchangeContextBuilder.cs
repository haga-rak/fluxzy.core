// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Threading.Tasks;

namespace Fluxzy.Core
{
    internal interface IExchangeContextBuilder
    {
        ValueTask<ExchangeContext> Create(Authority authority, bool secure);

        /// <summary>
        ///     Creates the context of an exchange carried by a connection whose state is known.
        ///     This default implementation applies the state once the context is created. A
        ///     builder that runs rules overrides it, so that the rules see the state.
        /// </summary>
        async ValueTask<ExchangeContext> Create(Authority authority, bool secure, DownstreamConnectionState state)
        {
            var context = await Create(authority, secure).ConfigureAwait(false);

            context.ClientHello ??= state.ClientHello;
            context.ClientH2Fingerprint ??= state.ClientH2Fingerprint;
            context.ClientHPackProfile ??= state.ClientHPackProfile;
            context.ClientStreamWindow ??= state.ClientStreamWindow;
            context.RemoteHostIp ??= state.PinnedIp;

            return context;
        }
    }
}
