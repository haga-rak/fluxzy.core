// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using Fluxzy.Clients;
using Fluxzy.Core.ClientHello;

namespace Fluxzy.Core
{
    internal static class ExchangeSourceProviderHelper
    {
        public static ExchangeSourceProvider GetSourceProvider(FluxzySetting setting,
            SecureConnectionUpdater secureConnectionUpdater,
            IIdProvider idProvider, ICertificateProvider certificateProvider,
            ProxyAuthenticationMethod proxyAuthenticationMethod, IExchangeContextBuilder contextBuilder,
            IDnsSolver dnsSolver, ClientHelloCollector? clientHelloCollector = null)
        {
            if (!setting.ReverseMode)
                return new ProtocolDetectingSourceProvider(
                    secureConnectionUpdater, idProvider,
                    proxyAuthenticationMethod, contextBuilder, dnsSolver,
                    setting.RecoverHostNameFromSni, clientHelloCollector);
            
            if (setting.ReverseModePlainHttp)
                return new ReverseProxyPlainExchangeSourceProvider(idProvider, setting.ReverseModeForcedPort, contextBuilder);

            return new ReverseProxyExchangeSourceProvider(certificateProvider, idProvider,
                setting.ReverseModeForcedPort, setting.ServeH2, contextBuilder, clientHelloCollector);
        }
    }
}
