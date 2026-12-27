# OIDC client authentication with a token file (workload identity)

Date: 2026-12-27
Status: Approved
Branch: `feat/oidc-client-assertion`

## Why

Signing users in needs `Oidc__ClientSecret`, a long-lived shared secret. Microsoft Entra workload identity can replace
it with a short-lived token the platform issues and rotates. The owner asked for this as an option, limited to user
sign-in, and built on a standard so it isn't tied to Entra.

## Goals

- SluiceBase can authenticate to the OIDC provider with a token read from a file instead of a client secret.
- It works with any provider that accepts a federated token as an RFC 7523 `client_assertion`, including Entra ID and
  Keycloak 26.7+. (Keycloak 26.6 requires `client_id` to equal the token's subject, and .NET always sends `client_id`.)
- Deployments that use a client secret behave exactly as before.

## Non-goals

- Metadata or target database credentials.
- `private_key_jwt` with a key SluiceBase holds and signs with itself.
- Hosts that offer a managed identity but no token file (App Service, Container Apps, VMs).
- SPIFFE's own assertion type, which is still an IETF draft.

## Approaches

| Approach | Trade-off |
|---|---|
| **Standard assertion from a token file (chosen)** | No new dependency and no Azure-specific code. The operator mounts a service account token explicitly |
| Entra-specific setting that reads `AZURE_FEDERATED_TOKEN_FILE` | Less YAML on AKS, but tied to Entra and its webhook |
| `Azure.Identity` | Also covers managed identity, but adds an Azure dependency for what is otherwise a file read |
| `Microsoft.Identity.Web` | Replaces the generic OIDC setup that other providers rely on |

The owner picked the first one.

## Design

**Setting.** `Oidc:ClientAssertionFile` is the path to a file holding a JWT. Empty by default; setting it turns the
feature on. `Oidc:ClientId` is still required.

**Requests.** When the setting is on, these parameters replace `client_secret`:

- `client_assertion_type` = `urn:ietf:params:oauth:client-assertion-type:jwt-bearer`
- `client_assertion` = the file's contents, trimmed

They go on both requests where the client authenticates:

1. The code exchange, through `OnAuthorizationCodeReceived`.
2. The pushed authorization request (PAR), through `OnPushAuthorization` and `HandleClientAuthentication()`. .NET uses
   PAR whenever the provider advertises it. Keycloak does and Entra doesn't, so testing with Entra alone won't exercise
   this path.

The file is read for every request and never cached, because Kubernetes replaces the token in place.

**Errors.**

- Startup fails with a message naming the settings if `ClientAssertionFile` and `ClientSecret` are both set.
- Startup fails if the file doesn't exist. Kubernetes mounts the volume before the container starts, so a missing file
  means a wrong path.
- A file that is unreadable or empty at sign-in fails that sign-in with an error naming the path. The token itself is
  never logged.

**MCP.** Nothing to change: MCP sign-in goes through the same OIDC login.

## Documentation

The README gets the new variable, `Oidc__ClientSecret` marked as required unless it is set, and a section covering:

- How it works, and that the provider must support mapping an external token to a client.
- A pod spec with a projected `serviceAccountToken` volume that sets its own audience.
- **Entra ID:** a federated credential on the app registration used for sign-in, audience `api://AzureADTokenExchange`
  (US Government and China clouds differ), and a cluster OIDC issuer that Entra can reach.
- **Keycloak 26.7+:** a Kubernetes identity provider, the client set to federated JWT authentication, and the realm
  issuer URL as the token's only audience.

## Testing

Unit tests in `tests/SluiceBase.Api.Tests` build the real auth registration and invoke its events:

- Code exchange and PAR both carry the assertion and no client secret.
- A replaced file is picked up on the next request.
- With only a client secret configured, neither request gets an assertion.
- Both settings together, and a missing file, fail at startup; an empty file fails the sign-in.

Unit tests can't show that a provider accepts the token. Before release, the full flow needs one sign-in against a real
Entra tenant and one against Keycloak 26.7+, which also exercises PAR.

## Calls made while writing this up

- Sending the assertion on PAR, which hadn't come up in discussion.
- Failing startup when the file is missing.
- The names `ClientAssertionFile` and `feat/oidc-client-assertion`.
