## h2ClientFingerprintFilter

### Description

Select exchanges according to the HTTP/2 fingerprint of the client, in the form introduced by Akamai: `1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p`. Its four parts are the SETTINGS the client announces, in the order sent; the increment of its first WINDOW_UPDATE on the connection, 0 when there is none; the PRIORITY frames sent before the first request, 0 when there is none; and the order of the pseudo-headers of the first request (m for :method, a for :authority, s for :scheme, p for :path). The fingerprint is read from the HTTP/2 connection of the client with fluxzy. For this, while a rule holds this filter, HTTP/2 is offered to clients even without the `ServeH2` option. An exchange that the client sent over HTTP/1.1 has no fingerprint and is never selected. On an archive, the filter reads the fingerprint stored with the exchange: it is there when the capture ran with a rule that reads the fingerprint, or with `FluxzySetting.SetCollectTlsClientFingerprint` for a client that spoke HTTP/2. The parts can be matched separately with `StartsWith`, `EndsWith`, `Contains` or `Regex`.

### Evaluation scope

Evaluation scope defines the timing where this filter will be applied. 

{.alert .alert-info}
:::
**onAuthorityReceived** This scope denotes the moment fluxzy is aware the destination authority. In a regular proxy connection, it will occur the moment where fluxzy parsed the CONNECT request.
:::

### YAML configuration name

    h2ClientFingerprintFilter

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

Retains only exchanges from clients with this exact HTTP/2 fingerprint.

```yaml
rules:
- filter:
    typeKind: H2ClientFingerprintFilter
    pattern: 1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p
    operation: Exact
  actions:
  - typeKind: ApplyCommentAction
    comment: filter was applied
```


Retains only exchanges from clients that send their pseudo-headers in the order :method, :path, :authority, :scheme.

```yaml
rules:
- filter:
    typeKind: H2ClientFingerprintFilter
    pattern: '|m,p,a,s'
    operation: EndsWith
  actions:
  - typeKind: ApplyCommentAction
    comment: filter was applied
```


Retains every exchange that a client sent over HTTP/2 and captures its fingerprint into the variable `user.h2`.

```yaml
rules:
- filter:
    typeKind: H2ClientFingerprintFilter
    pattern: (?<h2>.+)
    operation: Regex
  actions:
  - typeKind: ApplyCommentAction
    comment: filter was applied
```


### .NET reference

View definition of [H2ClientFingerprintFilter](https://docs.fluxzy.io/api/Fluxzy.Rules.Filters.H2ClientFingerprintFilter.html) for .NET integration.

### See also

This filter has no related filter

