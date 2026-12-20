## tlsClientFingerprintFilter

### Description

Select exchanges according to the TLS fingerprint of the client, in the JA4 form: `t13d1516h2_8daaf6152771_02713d6af862`. The fingerprint is computed from the ClientHello the client sends to fluxzy. It does not depend on the order of the ciphers and of the extensions, so it is stable for clients that shuffle them. An exchange that did not come through TLS has no fingerprint and is never selected. On an archive, the filter reads the fingerprint stored with the exchange: it is there when the capture ran with a rule that reads the fingerprint, or with `FluxzySetting.SetCollectTlsClientFingerprint`. The three sections of a JA4 can be matched separately with `StartsWith`, `EndsWith`, `Contains` or `Regex`.

### Evaluation scope

Evaluation scope defines the timing where this filter will be applied. 

{.alert .alert-info}
:::
**onAuthorityReceived** This scope denotes the moment fluxzy is aware the destination authority. In a regular proxy connection, it will occur the moment where fluxzy parsed the CONNECT request.
:::

### YAML configuration name

    tlsClientFingerprintFilter

### Settings

The following table describes the customizable properties available for this filter: 

{.property-table .property-table-filter}
:::
| Property | Type | Description | DefaultValue |
| :------- | :------- | :------- | -------- |
| pattern | string | The string pattern to search |  |
| operation | exact \| contains \| startsWith \| endsWith \| regex | The search operation performed | exact |
| caseSensitive | boolean | true if the Search should be case sensitive | false |
| inverted | boolean | Negate the filter result | false |
:::

### Example of usage

The following examples apply a comment to the filtered exchange

Retains only exchanges from clients with this exact JA4 fingerprint.

```yaml
rules:
- filter:
    typeKind: TlsClientFingerprintFilter
    pattern: t13d1516h2_8daaf6152771_02713d6af862
    operation: Exact
  actions:
  - typeKind: ApplyCommentAction
    comment: filter was applied
```


Retains only exchanges from clients that offer TLS 1.3 with HTTP/2 as first ALPN, 15 ciphers and 16 extensions.

```yaml
rules:
- filter:
    typeKind: TlsClientFingerprintFilter
    pattern: t13d1516h2_
    operation: StartsWith
  actions:
  - typeKind: ApplyCommentAction
    comment: filter was applied
```


Retains every exchange that came through TLS and captures its fingerprint into the variable `user.ja4`.

```yaml
rules:
- filter:
    typeKind: TlsClientFingerprintFilter
    pattern: (?<ja4>.+)
    operation: Regex
  actions:
  - typeKind: ApplyCommentAction
    comment: filter was applied
```


### .NET reference

View definition of [TlsClientFingerprintFilter](https://docs.fluxzy.io/api/Fluxzy.Rules.Filters.TlsClientFingerprintFilter.html) for .NET integration.

### See also

This filter has no related filter

