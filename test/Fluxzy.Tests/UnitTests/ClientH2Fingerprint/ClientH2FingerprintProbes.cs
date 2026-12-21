// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using Fluxzy.Clients.H2;
using Fluxzy.Core;
using Fluxzy.Core.Breakpoints;
using Fluxzy.Rules;
using Fluxzy.Rules.Filters;
using Action = Fluxzy.Rules.Action;

namespace Fluxzy.Tests.UnitTests.ClientH2Fingerprint
{
    /// <summary>
    ///     An action that records the HTTP/2 fingerprint it finds on the exchange context, and
    ///     declares that it reads it.
    /// </summary>
    internal sealed class ClientH2FingerprintProbeAction : Action, IClientH2FingerprintConsumer
    {
        private readonly FilterScope _scope;

        public ClientH2FingerprintProbeAction(FilterScope scope = FilterScope.RequestHeaderReceivedFromClient)
        {
            _scope = scope;
        }

        /// <summary>
        ///     One entry per run of the action, null when the context held no fingerprint.
        /// </summary>
        public ConcurrentQueue<H2Fingerprint?> Seen { get; } = new();

        public override FilterScope ActionScope => _scope;

        public override string DefaultDescription => "Records the HTTP/2 fingerprint of the client";

        public override ValueTask InternalAlter(
            ExchangeContext context, Exchange? exchange, Connection? connection, FilterScope scope,
            BreakPointManager breakPointManager)
        {
            Seen.Enqueue(context.ClientH2Fingerprint);

            return default;
        }
    }

    /// <summary>
    ///     The same record, by an action that does not declare that it reads the fingerprint.
    /// </summary>
    internal sealed class ClientH2FingerprintUndeclaredReaderAction : Action
    {
        public ConcurrentQueue<H2Fingerprint?> Seen { get; } = new();

        public override FilterScope ActionScope => FilterScope.RequestHeaderReceivedFromClient;

        public override string DefaultDescription => "Reads the HTTP/2 fingerprint without declaring it";

        public override ValueTask InternalAlter(
            ExchangeContext context, Exchange? exchange, Connection? connection, FilterScope scope,
            BreakPointManager breakPointManager)
        {
            Seen.Enqueue(context.ClientH2Fingerprint);

            return default;
        }
    }

    /// <summary>
    ///     A filter that declares that it reads the fingerprint, and matches when the context
    ///     holds one.
    /// </summary>
    internal sealed class ClientH2FingerprintProbeFilter : Filter, IClientH2FingerprintConsumer
    {
        public override FilterScope FilterScope => FilterScope.OnAuthorityReceived;

        protected override bool InternalApply(
            ExchangeContext? exchangeContext, IAuthority authority, IExchange? exchange,
            IFilteringContext? filteringContext)
        {
            return exchangeContext?.ClientH2Fingerprint != null;
        }

        public override IEnumerable<FilterExample> GetExamples()
        {
            yield break;
        }
    }
}
