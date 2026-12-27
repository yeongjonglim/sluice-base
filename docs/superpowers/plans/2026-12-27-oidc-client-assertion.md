# OIDC Client Assertion Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Let SluiceBase authenticate to its OIDC provider with a platform-issued token read from a file instead of a client secret.

**Architecture:** A small `ClientAssertionFile` class validates the setting at startup and writes the RFC 7523 parameters onto an `OpenIdConnectMessage`. `AuthSetup` calls it from the two OIDC events where the client authenticates: the code exchange and the pushed authorization request (PAR).

**Tech Stack:** .NET 11, `Microsoft.AspNetCore.Authentication.OpenIdConnect`, xunit.v3 on Microsoft.Testing.Platform.

**Spec:** `docs/superpowers/specs/2026-12-27-oidc-client-assertion-design.md`

## Global Constraints

- Setting: `Oidc:ClientAssertionFile` (`Oidc__ClientAssertionFile`), empty by default. Empty or whitespace means off.
- `client_assertion_type` is exactly `urn:ietf:params:oauth:client-assertion-type:jwt-bearer`.
- Read the file on every request; never cache it. Never log or put the token in an exception message.
- No new NuGet packages and no Azure- or Keycloak-specific code.
- Deployments using `Oidc:ClientSecret` behave exactly as before.
- Commit messages are a single subject line. Keep comments minimal and preserve existing ones.

## Review Focus

1. `appsettings.json` ships `"ClientSecret": ""`, so an unset secret reaches the handler as `""`, not null: no empty `client_secret` may be sent beside the assertion.
2. A setting that is present but blank (`Oidc__ClientAssertionFile=""` from a compose or Helm template) counts as off.
3. A token file ending in a newline is sent without it.
4. A token file that is empty at sign-in fails that sign-in with an error naming the path.
5. The setting points at the mounted directory instead of the file inside it: startup fails, same as a missing file.

Each is covered by a test in Task 1.

---

### Task 1: Send the token file as the client assertion

**Files:**
- Create: `src/SluiceBase.Api/Auth/ClientAssertionFile.cs`
- Modify: `src/SluiceBase.Api/Auth/AuthSetup.cs` (the `AddOpenIdConnect` block, line 93 onwards)
- Modify: `src/SluiceBase.Api/appsettings.json` (the `Oidc` section)
- Test: `tests/SluiceBase.Api.Tests/ClientAssertionFileTests.cs`

**Interfaces:**
- Produces, in namespace `SluiceBase.Api.Auth`:

```csharp
internal sealed class ClientAssertionFile
{
    // Null when the setting is blank. Throws InvalidOperationException when the config is unusable.
    public static ClientAssertionFile? FromConfiguration(IConfiguration config);
    public Task ApplyAsync(OpenIdConnectMessage message, CancellationToken ct);
}
```

- [ ] **Step 1: Write the failing tests**

Set up with `Host.CreateApplicationBuilder()`, `builder.Configuration.AddInMemoryCollection(...)` and `builder.AddSluiceBaseAuth()`. Always set `Oidc:Authority` to `https://idp.example` and `Oidc:ClientId` to `sluicebase`. Get options from `IOptionsMonitor<OpenIdConnectOptions>.Get(OpenIdConnectDefaults.AuthenticationScheme)`. Put token files in a `Directory.CreateTempSubdirectory()` that the test class deletes on dispose.

Two helpers invoke the real events and return what they produced:
- `RedeemCodeAsync(options)` builds an `AuthorizationCodeReceivedContext` whose `TokenEndpointRequest` is `new OpenIdConnectMessage { ClientSecret = options.ClientSecret }`, as the handler does. It calls `options.Events.AuthorizationCodeReceived` and returns `TokenEndpointRequest`.
- `PushAsync(options)` builds a `PushedAuthorizationContext` with a new `OpenIdConnectMessage`, calls `options.Events.PushAuthorization` and returns the context.

Tests and their assertions:

```csharp
private const string JwtBearer = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";

// CodeExchange_SendsTheTokenInsteadOfASecret: file "token-1\n", Oidc:ClientSecret = ""
Assert.Equal(JwtBearer, request.ClientAssertionType);
Assert.Equal("token-1", request.ClientAssertion);
Assert.False(request.Parameters.ContainsKey("client_secret"));

// PushedAuthorization_SendsTheTokenAndHandlesClientAuthentication: file "token-1\n"
Assert.True(context.HandledClientAuthentication);
Assert.Equal(JwtBearer, context.ProtocolMessage.ClientAssertionType);
Assert.Equal("token-1", context.ProtocolMessage.ClientAssertion);
Assert.False(context.ProtocolMessage.Parameters.ContainsKey("client_secret"));

// CodeExchange_ReadsTheFileAgainForEachRequest: redeem, overwrite the file with "token-2", redeem with the same options
Assert.Equal("token-2", second.ClientAssertion);

// ClientSecretOnly_SendsNoAssertion: [Theory] with Oidc:ClientAssertionFile null, "" and " "; secret "s3cret"
Assert.Equal("s3cret", request.ClientSecret);
Assert.Null(request.ClientAssertion);
Assert.Null(request.ClientAssertionType);
Assert.False(pushContext.HandledClientAuthentication);
Assert.Null(pushContext.ProtocolMessage.ClientAssertion);

// Startup_FailsWhenBothAreSet: valid file and secret "s3cret"
var ex = Assert.Throws<InvalidOperationException>(() => builder.AddSluiceBaseAuth());
Assert.Contains("Oidc:ClientAssertionFile", ex.Message);
Assert.Contains("Oidc:ClientSecret", ex.Message);

// Startup_FailsWhenTheFileDoesNotExist: a missing path, and separately the temp directory itself
var ex = Assert.Throws<InvalidOperationException>(() => builder.AddSluiceBaseAuth());
Assert.Contains(path, ex.Message);

// CodeExchange_FailsWhenTheFileIsEmpty: file is valid at startup, then overwritten with "\n"
var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => RedeemCodeAsync(options));
Assert.Contains(path, ex.Message);
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test --project tests/SluiceBase.Api.Tests -- --filter-class "*ClientAssertionFileTests"`
Expected: the assertion, startup and empty-file tests FAIL; `ClientSecretOnly_SendsNoAssertion` passes, since it pins today's behaviour.

- [ ] **Step 3: Implement `ClientAssertionFile`**

- `FromConfiguration` treats a blank `Oidc:ClientSecret` as unset. It uses `File.Exists`, which is false for directories.
- `ApplyAsync` reads and trims the file, throws `InvalidOperationException` naming the path if the result is empty, then sets `ClientAssertionType` and `ClientAssertion`, and sets `ClientSecret` to null, which removes the parameter. Let I/O exceptions through: they already name the path.

- [ ] **Step 4: Wire it into `AuthSetup`**

- Call `ClientAssertionFile.FromConfiguration(config)` in the body of `AddSluiceBaseAuth`, before `AddAuthentication`, not inside the options lambda. The lambda runs on first use, so a bad config would otherwise surface at the first sign-in instead of at startup.
- Only when the result isn't null, set `options.Events.OnAuthorizationCodeReceived` to apply it to `ctx.TokenEndpointRequest!`, and `options.Events.OnPushAuthorization` to apply it to `ctx.ProtocolMessage` and then call `ctx.HandleClientAuthentication()`. Pass `ctx.HttpContext.RequestAborted`.
- Comment the PAR handler with why it exists: .NET pushes the authorization request whenever the provider advertises PAR (Keycloak does, Entra doesn't).

- [ ] **Step 5: Add `"ClientAssertionFile": ""`** after `ClientSecret` in the `Oidc` section of `appsettings.json`.

- [ ] **Step 6: Run the whole test project**

Run: `dotnet test --project tests/SluiceBase.Api.Tests`
Expected: all tests pass, with no new build warnings.

- [ ] **Step 7: Check the build left generated files alone**

Run: `git status --short`
Expected: only the four files above, plus the already untracked `.impeccable/` and `.playwright-cli/`. `openapi.json` is unchanged.

- [ ] **Step 8: Commit**

```bash
git add src/SluiceBase.Api/Auth src/SluiceBase.Api/appsettings.json tests/SluiceBase.Api.Tests/ClientAssertionFileTests.cs
git commit -m "Support OIDC client authentication with a token file"
```

### Task 2: README

**Files:**
- Modify: `README.md` (the environment variable table and `## OIDC setup`)

**Interfaces:**
- Consumes: the setting `Oidc__ClientAssertionFile` from Task 1.

- [ ] **Step 1: Update the variable table**

- `Oidc__ClientSecret`: Required becomes `✓ unless Oidc__ClientAssertionFile is set`.
- Add below it: `Oidc__ClientAssertionFile`, not required, default `—`, "Path to a token file used instead of a client secret. See [Signing in without a client secret](#signing-in-without-a-client-secret)".

- [ ] **Step 2: Add `### Signing in without a client secret`** at the end of `## OIDC setup`, covering:

- What it does: sends the file's token as an RFC 7523 `client_assertion`, re-reading it each time so rotated tokens are picked up. Setting both this and the secret stops startup.
- The provider must be able to map an external token to the client. Entra ID and Keycloak 26.7+ can. `private_key_jwt` with your own key isn't supported, nor are managed identities on hosts without a token file.
- This pod spec, with a note that each provider below gives its audience:

```yaml
spec:
  serviceAccountName: sluicebase
  containers:
    - name: sluicebase
      image: ghcr.io/yeongjonglim/sluice-base:latest
      env:
        - name: Oidc__ClientAssertionFile
          value: /var/run/secrets/oidc/token
      volumeMounts:
        - name: oidc-token
          mountPath: /var/run/secrets/oidc
          readOnly: true
  volumes:
    - name: oidc-token
      projected:
        sources:
          - serviceAccountToken:
              path: token
              audience: api://AzureADTokenExchange
              expirationSeconds: 3600
```

- **Entra ID:** on the app registration used for sign-in, add a federated credential under **Certificates & secrets → Federated credentials** with the cluster's OIDC issuer URL, subject `system:serviceaccount:<namespace>:sluicebase` and audience `api://AzureADTokenExchange` (`api://AzureADTokenExchangeUSGov` for US Government, `api://AzureADTokenExchangeChina` for China). Entra must be able to reach the issuer URL. The AKS workload identity webhook isn't needed.
- **Keycloak 26.7+:** add a **Kubernetes** identity provider. On the client's **Credentials** tab, set the authenticator to **Signed JWT - Federated**, with that provider's alias and the federated subject `system:serviceaccount:<namespace>:sluicebase`. The audience is the realm issuer URL, and `expirationSeconds` can be at most 3600. Realms created before the upgrade also need that step added to their client authentication flow. Link the [Keycloak guide](https://www.keycloak.org/docs/latest/server_admin/).

- [ ] **Step 3: Check the anchor** `#signing-in-without-a-client-secret` matches the heading, and the names match Task 1.

- [ ] **Step 4: Commit**

```bash
git add README.md
git commit -m "Document signing in without an OIDC client secret"
```

## Before release (needs real providers)

- One sign-in against a real Entra tenant.
- One sign-in against Keycloak 26.7+, which exercises PAR and confirms Keycloak accepts the `client_id` that .NET sends beside the assertion.

Record both as outstanding in the PR summary until someone has done them.
