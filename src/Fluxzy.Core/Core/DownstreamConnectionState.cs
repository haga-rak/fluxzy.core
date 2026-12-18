// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Net;
using System.Threading.Tasks;
using Fluxzy.Core.ClientHello;

namespace Fluxzy.Core
{
    /// <summary>
    ///     What is known about a client connection and applies to every exchange it carries.
    /// </summary>
    internal sealed class DownstreamConnectionState
    {
        /// <summary>
        ///     The fingerprint of the ClientHello the client opened the connection with.
        ///     Null when it was not collected or could not be parsed.
        /// </summary>
        public TlsClientHelloFingerprint? ClientHello { get; set; }

        /// <summary>
        ///     The IP the client asked to reach, when the authority was renamed after the server
        ///     name of its ClientHello. Exchanges keep targeting it unless a rule forces another one.
        /// </summary>
        public IPAddress? PinnedIp { get; set; }
    }

    /// <summary>
    ///     Decorates an exchange context builder so that every context created for a connection
    ///     receives the state of that connection.
    /// </summary>
    internal sealed class ConnectionBoundExchangeContextBuilder : IExchangeContextBuilder
    {
        private readonly IExchangeContextBuilder _inner;
        private readonly DownstreamConnectionState _state;

        public ConnectionBoundExchangeContextBuilder(IExchangeContextBuilder inner, DownstreamConnectionState state)
        {
            _inner = inner;
            _state = state;
        }

        public ValueTask<ExchangeContext> Create(Authority authority, bool secure)
        {
            return _inner.Create(authority, secure, _state);
        }
    }
}
