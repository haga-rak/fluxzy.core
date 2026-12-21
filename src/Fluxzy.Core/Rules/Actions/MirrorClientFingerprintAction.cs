// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Collections.Generic;
using System.Threading.Tasks;
using Fluxzy.Clients.H2;
using Fluxzy.Clients.Ssl;
using Fluxzy.Clients.Ssl.Mirror;
using Fluxzy.Core;
using Fluxzy.Core.Breakpoints;
using Fluxzy.Core.ClientHello;

namespace Fluxzy.Rules.Actions
{
    /// <summary>
    ///     Present the TLS fingerprint and the HTTP/2 fingerprint of the client to the remote
    ///     server.
    /// </summary>
    [ActionMetadata(
        "Present the TLS fingerprint and the HTTP/2 fingerprint of the client to the remote server. " +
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
        "When the client speaks HTTP/2 and the remote too, the HTTP/2 connection to the remote opens as the one " +
        "of the client did: the same SETTINGS in the same order, settings fluxzy does not know included, " +
        "the same WINDOW_UPDATE and PRIORITY frames, the same first stream, and requests with the pseudo-headers " +
        "in the order of the client and the priority its first request carried. " +
        "For this, while a rule holds this action, HTTP/2 is offered to clients even without the `ServeH2` option; " +
        "`ServeHttp11Action` keeps a host on HTTP/1.1. " +
        "A client that speaks HTTP/1.1 has no HTTP/2 fingerprint: when the remote picks HTTP/2 for it, " +
        "the HTTP/2 connection opens as fluxzy does. " +
        "Two things of an HTTP/2 fingerprint cannot be honoured by fluxzy: server push, and frames above 128 KB. " +
        "With `BestEffort`, push is announced as disabled and the frame size is lowered, so the remote may see " +
        "another HTTP/2 fingerprint than the one of the client. " +
        "With `Exact`, they are announced as the client did, and the connection fails if the remote makes use of them.")]
    public class MirrorClientFingerprintAction : Action, IClientHelloConsumer, IClientH2FingerprintConsumer,
        ITlsFingerprintAction
    {
        public override FilterScope ActionScope => FilterScope.RequestHeaderReceivedFromClient;

        public override string DefaultDescription => "Mirror client fingerprint";

        ClientHelloCaptureMode IClientHelloConsumer.ClientHelloCapture => ClientHelloCaptureMode.InHandshake;

        public override ValueTask InternalAlter(
            ExchangeContext context, Exchange? exchange, Connection? connection, FilterScope scope,
            BreakPointManager breakPointManager)
        {
            var policy = context.FluxzySetting?.FingerprintMirrorPolicy ?? FingerprintMirrorPolicy.BestEffort;

            // The last rule that shapes the ClientHello decides: a fingerprint set earlier goes.
            context.AdvancedTlsSettings.ClientHelloMirror = ClientHelloMirror.For(context.ClientHello, policy);
            context.AdvancedTlsSettings.TlsFingerPrint = null;

            // The same for HTTP/2. A client that speaks HTTP/1.1 has no fingerprint: the
            // connection then opens as fluxzy does, whatever an earlier rule asked for.
            var h2Mirror = context.ClientH2Fingerprint?.GetMirror(policy);

            context.AdvancedTlsSettings.ClientH2Mirror = h2Mirror;

            context.AdvancedTlsSettings.H2StreamSetting =
                h2Mirror == null ? null : new H2StreamSetting { Fingerprint = h2Mirror.Sent };

            return default;
        }

        public override IEnumerable<ActionExample> GetExamples()
        {
            yield return new ActionExample(
                "Present to the remote the TLS and HTTP/2 fingerprints of the client that made the request",
                new MirrorClientFingerprintAction());
        }
    }
}
