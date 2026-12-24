// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Net;
using System.Threading.Tasks;
using Fluxzy.Clients.H2;
using Fluxzy.Clients.H2.Encoder;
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
        ///     The HTTP/2 fingerprint of the client, known once its first request is read.
        ///     Null before that, when it is not collected, when the client sent more than a
        ///     fingerprint holds, or when the connection does not speak HTTP/2.
        /// </summary>
        public H2Fingerprint? ClientH2Fingerprint { get; set; }

        /// <summary>
        ///     How the client indexes its HTTP/2 header fields, learned as its requests are
        ///     read. Null when the HTTP/2 fingerprint is not collected.
        /// </summary>
        public HPackEncodingProfile? ClientHPackProfile { get; set; }

        /// <summary>
        ///     How the client enlarges the window of a stream it opens, learned as its frames
        ///     are read. Null when the HTTP/2 fingerprint is not collected.
        /// </summary>
        public H2ClientStreamWindow? ClientStreamWindow { get; set; }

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

        public DownstreamConnectionState State => _state;

        public ValueTask<ExchangeContext> Create(Authority authority, bool secure)
        {
            return _inner.Create(authority, secure, _state);
        }
    }
}
