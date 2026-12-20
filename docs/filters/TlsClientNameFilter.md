## tlsClientNameFilter

### Description

Select exchanges according to the client that the TLS fingerprint belongs to: `Chrome`, `Firefox`, `curl`. The name comes from a database of known JA4 fingerprints, on a best effort basis: fluxzy ships a small one, that `FluxzySetting.SetTlsClientDatabase` completes or replaces. A TLS fingerprint identifies a TLS stack, not a product: clients built on the same stack share it, and the filter selects the exchange when one of the clients known for the fingerprint matches. The pattern is tested against the name alone, then against the name followed by the platform and the version when the database gives them. An exchange whose fingerprint is unknown, or that did not come through TLS, is never selected. On an archive, the filter names the fingerprint stored with the exchange with the database shipped with fluxzy. Use `TlsClientFingerprintFilter` to select on the fingerprint itself.

### Evaluation scope

Evaluation scope defines the timing where this filter will be applied. 

{.alert .alert-info}
:::
**onAuthorityReceived** This scope denotes the moment fluxzy is aware the destination authority. In a regular proxy connection, it will occur the moment where fluxzy parsed the CONNECT request.
:::

### YAML configuration name

    tlsClientNameFilter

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

Retains only exchanges from clients whose TLS fingerprint is the one of Firefox.

```yaml
rules:
- filter:
    typeKind: TlsClientNameFilter
    pattern: Firefox
    operation: Exact
  actions:
  - typeKind: ApplyCommentAction
    comment: filter was applied
```


Retains only exchanges from clients whose TLS fingerprint is known on Windows.

```yaml
rules:
- filter:
    typeKind: TlsClientNameFilter
    pattern: Windows
    operation: Contains
  actions:
  - typeKind: ApplyCommentAction
    comment: filter was applied
```


### .NET reference

View definition of [TlsClientNameFilter](https://docs.fluxzy.io/api/Fluxzy.Rules.Filters.TlsClientNameFilter.html) for .NET integration.

### See also

This filter has no related filter

