## addAuthorizationBearerAction

### Description

Set the Authorization header of the request to a Bearer token. An Authorization header sent by the client is replaced. The token accepts variables, as `${env.API_TOKEN}`.

### Evaluation scope

Evaluation scope defines the timing where this filter will be applied. 

{.alert .alert-info}
:::
**requestHeaderReceivedFromClient** This scope occurs the moment fluxzy parsed the request header receiveid from client
:::

### YAML configuration name

addAuthorizationBearerAction

### Settings

The following table describes the customizable properties available for this action: 

{.property-table .property-table-action}
:::
| Property | Type | Description | DefaultValue |
| :------- | :------- | :------- | -------- |
| token | string | The token, without the `Bearer` prefix. Accepts variables. |  |

:::
### Example of usage

The following examples apply this action to any exchanges

Add Authorization Bearer token to the request header.

```yaml
rules:
- filter:
    typeKind: AnyFilter
  actions:
  - typeKind: AddAuthorizationBearerAction
    token: your_token_here
```


Take the token from an environment variable of the fluxzy process, so that the rule file holds no secret.

```yaml
rules:
- filter:
    typeKind: AnyFilter
  actions:
  - typeKind: AddAuthorizationBearerAction
    token: ${env.API_TOKEN}
```



### .NET reference

View definition of [AddAuthorizationBearerAction](https://docs.fluxzy.io/api/Fluxzy.Rules.Actions.AddAuthorizationBearerAction.html) for .NET integration.

### See also

This action has no related action

