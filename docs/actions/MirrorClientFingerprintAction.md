## mirrorClientFingerprintAction

### Description

Present the TLS fingerprint and the HTTP/2 fingerprint of the client to the remote server. The connection to the remote is opened with the ClientHello the client sent to fluxzy (same cipher suites, extensions and parameters, in the same order) instead of the one of fluxzy, so a server that looks at JA3 or JA4 sees the client and not the proxy. What belongs to one connection is made again: random, session id, server name, key shares, GREASE values and padding, and a client that shuffles its extensions gets them shuffled. An extension fluxzy does not know is sent as the client sent it. The setting `FingerprintMirrorPolicy` decides what happens to what the client offers and fluxzy cannot negotiate (a cipher suite, a group, an extension that commits the client to something). With `BestEffort`, the default, it is not offered: a handshake never fails because of the mirror, but the JA4 seen by the remote may differ from the one of the client. With `Exact`, it is offered as the client did: the exchange is answered with a 528 when the handshake fails because the server built on it, or when the client sent no ClientHello. The action takes no parameter: the filter of the rule selects the clients that are mirrored. It has no effect on an exchange sent to the remote without TLS. When the client speaks HTTP/2 and the remote too, the HTTP/2 connection to the remote opens as the one of the client did: the same SETTINGS in the same order, settings fluxzy does not know included, the same WINDOW_UPDATE and PRIORITY frames, the same first stream, and requests with the pseudo-headers in the order of the client and the priority its first request carried. For this, while a rule holds this action, HTTP/2 is offered to clients even without the `ServeH2` option; `ServeHttp11Action` keeps a host on HTTP/1.1. A client that speaks HTTP/1.1 has no HTTP/2 fingerprint: when the remote picks HTTP/2 for it, the HTTP/2 connection opens as fluxzy does. Two things of an HTTP/2 fingerprint cannot be honoured by fluxzy: server push, and frames above 128 KB. With `BestEffort`, push is announced as disabled and the frame size is lowered, so the remote may see another HTTP/2 fingerprint than the one of the client. With `Exact`, they are announced as the client did, and the connection fails if the remote makes use of them.

### Evaluation scope

Evaluation scope defines the timing where this filter will be applied. 

{.alert .alert-info}
:::
**requestHeaderReceivedFromClient** This scope occurs the moment fluxzy parsed the request header receiveid from client
:::

### YAML configuration name

mirrorClientFingerprintAction

### Settings

This action has no specific characteristic

### Example of usage

The following examples apply this action to any exchanges

Present to the remote the TLS and HTTP/2 fingerprints of the client that made the request.

```yaml
rules:
- filter:
    typeKind: AnyFilter
  actions:
  - typeKind: MirrorClientFingerprintAction
```



### .NET reference

View definition of [MirrorClientFingerprintAction](https://docs.fluxzy.io/api/Fluxzy.Rules.Actions.MirrorClientFingerprintAction.html) for .NET integration.

### See also

This action has no related action

