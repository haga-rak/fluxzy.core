// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Threading.Tasks;
using Fluxzy.Rules;

namespace Fluxzy.Core
{
    internal class ExchangeContextBuilder : IExchangeContextBuilder
    {
        private readonly ProxyRuntimeSetting _runtimeSetting;

        public ExchangeContextBuilder(ProxyRuntimeSetting runtimeSetting)
        {
            _runtimeSetting = runtimeSetting;
        }

        public ValueTask<ExchangeContext> Create(Authority authority, bool secure)
        {
            return _runtimeSetting.EnforceRules(CreateContext(authority, secure), FilterScope.OnAuthorityReceived);
        }

        public async ValueTask<ExchangeContext> Create(
            Authority authority, bool secure, DownstreamConnectionState state)
        {
            var context = CreateContext(authority, secure);

            // Set before the rules run, so that they can read it.
            context.ClientHello = state.ClientHello;
            context.ClientH2Fingerprint = state.ClientH2Fingerprint;
            context.ClientHPackProfile = state.ClientHPackProfile;
            context.ClientStreamWindow = state.ClientStreamWindow;

            await _runtimeSetting.EnforceRules(context, FilterScope.OnAuthorityReceived).ConfigureAwait(false);

            // Applied after the rules: a remote IP forced by a rule wins over the pinned one.
            context.RemoteHostIp ??= state.PinnedIp;

            return context;
        }

        private ExchangeContext CreateContext(Authority authority, bool secure)
        {
            return new ExchangeContext(authority,
                _runtimeSetting.VariableContext, _runtimeSetting.StartupSetting,
                _runtimeSetting.ActionMapping) {
                Secure = secure
            };
        }
    }
}
