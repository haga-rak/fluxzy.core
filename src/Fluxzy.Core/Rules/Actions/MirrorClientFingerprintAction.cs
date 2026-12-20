// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Collections.Generic;
using System.Threading.Tasks;
using Fluxzy.Clients.Ssl;
using Fluxzy.Clients.Ssl.Mirror;
using Fluxzy.Core;
using Fluxzy.Core.Breakpoints;
using Fluxzy.Core.ClientHello;

namespace Fluxzy.Rules.Actions
{
    /// <summary>
    ///     Present the TLS fingerprint of the client to the remote server.
    /// </summary>
    [ActionMetadata(
        "Present the TLS fingerprint of the client to the remote server. " +
        "The connection to the remote is opened with the ClientHello the client sent to fluxzy " +
        "(same cipher suites, extensions and parameters, in the same order) instead of the one of fluxzy, " +
        "so a server that looks at JA3 or JA4 sees the client and not the proxy. " +
        "What belongs to one connection is made again: random, session id, server name, key shares, " +
        "GREASE values and padding, and a client that shuffles its extensions gets them shuffled. " +
        "An extension fluxzy does not know is sent as the client sent it. " +
        "The setting `FingerprintMirrorPolicy` decides what happens to what the client offers and fluxzy " +
        "cannot negotiate (a cipher suite, a group, an extension that commits the client to something). " +
        "With `BestEffort`, the default, it is not offered: a handshake never fails because of the mirror, " +
        "but the JA4 seen by the remote may differ from the one of the client. " +
        "With `Exact`, it is offered as the client did: the exchange is answered with a 528 when the " +
        "handshake fails because the server built on it, or when the client sent no ClientHello. " +
        "The action takes no parameter: the filter of the rule selects the clients that are mirrored. " +
        "It has no effect on an exchange sent to the remote without TLS. " +
        "HTTP/2 settings are not mirrored.")]
    public class MirrorClientFingerprintAction : Action, IClientHelloConsumer, ITlsFingerprintAction
    {
        public override FilterScope ActionScope => FilterScope.RequestHeaderReceivedFromClient;

        public override string DefaultDescription => "Mirror client fingerprint";

        ClientHelloCaptureMode IClientHelloConsumer.ClientHelloCapture => ClientHelloCaptureMode.InHandshake;

        public override ValueTask InternalAlter(
            ExchangeContext context, Exchange? exchange, Connection? connection, FilterScope scope,
            BreakPointManager breakPointManager)
        {
            // The last rule that shapes the ClientHello decides: a fingerprint set earlier goes.
            context.AdvancedTlsSettings.ClientHelloMirror = ClientHelloMirror.For(
                context.ClientHello,
                context.FluxzySetting?.FingerprintMirrorPolicy ?? FingerprintMirrorPolicy.BestEffort);
            context.AdvancedTlsSettings.TlsFingerPrint = null;

            return default;
        }

        public override IEnumerable<ActionExample> GetExamples()
        {
            yield return new ActionExample(
                "Present to the remote the TLS fingerprint of the client that made the request",
                new MirrorClientFingerprintAction());
        }
    }
}
