## originFilter

### Description

Select exchanges going to one of the listed origins. An origin is a scheme, a host and a port, written as the start of a URL: `https://api.example.com`, `http://localhost:5001`. The scheme is `http` or `https`, and a port left out is the one of the scheme. The host is compared as a whole, without regard to case. An exchange in plain HTTP is not selected by an `https` origin.

### Evaluation scope

Evaluation scope defines the timing where this filter will be applied. 

{.alert .alert-info}
:::
**onAuthorityReceived** This scope denotes the moment fluxzy is aware the destination authority. In a regular proxy connection, it will occur the moment where fluxzy parsed the CONNECT request.
:::

### YAML configuration name

    originFilter

### Settings

The following table describes the customizable properties available for this filter: 

{.property-table .property-table-filter}
:::
| Property | Type | Description | DefaultValue |
| :------- | :------- | :------- | -------- |
| origins | array of strings | The origins to select, each as `scheme://host` or `scheme://host:port`. Accepts variables. | [] |
| inverted | boolean | Negate the filter result | false |
:::

### Example of usage

The following examples apply a comment to the filtered exchange

Select the exchanges going to `api.example.com` over HTTPS.

```yaml
rules:
- filter:
    typeKind: OriginFilter
    origins:
    - https://api.example.com
  actions:
  - typeKind: ApplyCommentAction
    comment: filter was applied
```


Select the exchanges going to one of several origins: two hosts over HTTPS and a local server in plain HTTP.

```yaml
rules:
- filter:
    typeKind: OriginFilter
    origins:
    - https://api.example.com
    - https://billing.example.com
    - http://localhost:5001
  actions:
  - typeKind: ApplyCommentAction
    comment: filter was applied
```


### .NET reference

View definition of [OriginFilter](https://docs.fluxzy.io/api/Fluxzy.Rules.Filters.RequestFilters.OriginFilter.html) for .NET integration.

### See also

This filter has no related filter

