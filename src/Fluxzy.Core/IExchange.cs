// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using Fluxzy.Clients.H11;
using Fluxzy.Utils.ProcessTracking;
using System.Collections.Generic;

namespace Fluxzy
{
    public interface IExchange
    {
        int Id { get; }

        string FullUrl { get; }

        string KnownAuthority { get; }

        int KnownPort { get; }

        string HttpVersion { get; }

        string Method { get; }

        string Path { get; }

        int StatusCode { get; }

        string? EgressIp { get; }

        /// <summary>
        ///     The JA4 fingerprint of the TLS ClientHello the client opened its connection to
        ///     fluxzy with. Null when the exchange did not come through TLS or when nothing
        ///     asked for the fingerprint to be collected. An implementation that predates this
        ///     member has none.
        /// </summary>
        string? ClientJa4 => null;

        /// <summary>
        ///     The HTTP/2 fingerprint of the client, in the form introduced by Akamai:
        ///     <c>SETTINGS|WINDOW_UPDATE|PRIORITY|pseudo-header order</c>, as in
        ///     <c>1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p</c>. Null when the client
        ///     did not send this exchange over HTTP/2 or when nothing asked for the fingerprint
        ///     to be collected. An implementation that predates this member has none.
        /// </summary>
        string? ClientH2Fingerprint => null;

        string? Comment { get; }

        HashSet<Tag>? Tags { get; }

        bool IsWebSocket { get; }

        List<WsMessage>? WebSocketMessages { get; }

        Agent? Agent { get; }

        ProcessInfo? ProcessInfo { get; }

        List<ClientError> ClientErrors { get; }

        IEnumerable<HeaderFieldInfo> GetRequestHeaders();

        IEnumerable<HeaderFieldInfo>? GetResponseHeaders();

        IEnumerable<HeaderFieldInfo>? GetRequestTrailers();

        IEnumerable<HeaderFieldInfo>? GetResponseTrailers();
    }
}
