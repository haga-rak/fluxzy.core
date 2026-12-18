// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace Fluxzy.Core.ClientHello
{
    /// <summary>
    ///     What reading the ClientHello of a tunnel changed, before its exchange context is created.
    /// </summary>
    internal readonly struct TunnelClientHello
    {
        public TunnelClientHello(
            Stream stream, Authority authority, DownstreamConnectionState? state, ClientHelloReadResult? readResult)
        {
            Stream = stream;
            Authority = authority;
            State = state;
            ReadResult = readResult;
        }

        /// <summary>
        ///     The stream to use from now on.
        /// </summary>
        public Stream Stream { get; }

        /// <summary>
        ///     The authority of the tunnel, renamed after the server name when it was recovered.
        /// </summary>
        public Authority Authority { get; }

        /// <summary>
        ///     Null when nothing has to follow the connection.
        /// </summary>
        public DownstreamConnectionState? State { get; }

        /// <summary>
        ///     Null when nothing was read. Otherwise it holds data.
        /// </summary>
        public ClientHelloReadResult? ReadResult { get; }

        /// <summary>
        ///     The step shared by the CONNECT and SOCKS5 tunnels, between the moment the tunnel is
        ///     accepted and the moment its exchange context is created.
        ///     The ClientHello is read here in two cases. A rule reads its fingerprint at
        ///     authority scope. Or the target of the tunnel is an IP and the host name is to be
        ///     recovered from the SNI, so that authority-scope rules see the name: the IP is then
        ///     pinned, which keeps the upstream connection off the resolver.
        /// </summary>
        public static async ValueTask<TunnelClientHello> ReadBeforeAuthorityRulesAsync(
            ClientHelloCollector collector, Stream stream, Authority authority,
            bool recoverHostNameFromSni, CancellationToken token)
        {
            IPAddress? targetIp = null;
            var recover = recoverHostNameFromSni && IPAddress.TryParse(authority.HostName, out targetIp);

            var readResult = await collector.ReadBeforeAuthorityRulesAsync(stream, recover, token)
                                            .ConfigureAwait(false);

            // A client that sent nothing in the allowed time is handled as if nothing was tried.
            if (readResult == null || !readResult.HasData)
                return new TunnelClientHello(stream, authority, null, null);

            DownstreamConnectionState? state = null;

            // A server name that is itself an IP names nothing.
            if (recover && !string.IsNullOrWhiteSpace(readResult.ServerName)
                        && !IPAddress.TryParse(readResult.ServerName, out _)) {
                authority = new Authority(readResult.ServerName, authority.Port, authority.Secure);
                state = new DownstreamConnectionState { PinnedIp = targetIp };
            }

            if (readResult.Fingerprint != null) {
                state ??= new DownstreamConnectionState();
                state.ClientHello = readResult.Fingerprint;
            }

            return new TunnelClientHello(readResult.Stream, authority, state, readResult);
        }

        /// <summary>
        ///     Gives the builder to use for the exchanges of a connection, bound to its state when
        ///     it has one.
        /// </summary>
        public static IExchangeContextBuilder Bind(IExchangeContextBuilder contextBuilder, DownstreamConnectionState? state)
        {
            return state == null ? contextBuilder : new ConnectionBoundExchangeContextBuilder(contextBuilder, state);
        }

        /// <summary>
        ///     To call after the handshake. When the fingerprint was collected during the
        ///     handshake, the context of the tunnel was created without it: it is set here, and
        ///     the returned builder gives it to the exchanges that follow.
        /// </summary>
        public static IExchangeContextBuilder BindHandshakeFingerprint(
            IExchangeContextBuilder contextBuilder, DownstreamConnectionState? state,
            ExchangeContext tunnelContext, TlsClientHelloFingerprint? fingerprint)
        {
            if (fingerprint == null || ReferenceEquals(state?.ClientHello, fingerprint))
                return contextBuilder;

            tunnelContext.ClientHello = fingerprint;

            if (state != null) {
                // The builder is already bound to this state.
                state.ClientHello = fingerprint;

                return contextBuilder;
            }

            return new ConnectionBoundExchangeContextBuilder(
                contextBuilder, new DownstreamConnectionState { ClientHello = fingerprint });
        }
    }
}
