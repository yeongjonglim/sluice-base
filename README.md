# SluiceBase

![Frontend Coverage](https://raw.githubusercontent.com/yeongjonglim/sluice-base/gh-pages/badges/frontend-coverage.svg)

SluiceBase is a self-hosted database query gateway. It gives a team controlled, auditable access to databases — secured by OIDC authentication, per-user permissions, and an optional approval workflow for write operations.

## Features

- **OIDC authentication** — integrates with any OIDC provider (Keycloak, Auth0, Entra ID, etc.)
- **Permission model** — assign read/write permissions per user and database
- **Write approval workflow** — write requests require approval before execution
- **Query history** — all queries are logged with results
- **Schema browser** — explore table schemas directly in the UI
- **Customisable branding** — app name, colour, logo, and favicon configurable at runtime

## Architecture

A single Docker container runs the .NET 11 API which also serves the React frontend. The only external dependencies at runtime are a PostgreSQL database (metadata store) and an OIDC provider.

```
Browser → SluiceBase (React SPA + .NET 11 API) → PostgreSQL (metadata)
                                                 → Target databases
                                                 → OIDC provider
```

## Quick start

### Prerequisites

- Docker
- PostgreSQL 16+ (metadata store)
- An OIDC provider with a confidential client configured (see [OIDC setup](#oidc-setup))

### Docker Compose

```yaml
services:
  postgres:
    image: postgres:17-alpine
    environment:
      POSTGRES_USER: sluicebase
      POSTGRES_PASSWORD: changeme
      POSTGRES_DB: sluicebase
    volumes:
      - postgres-data:/var/lib/postgresql/data

  app:
    image: ghcr.io/yeongjonglim/sluice-base:latest
    ports:
      - "8080:8080"
    environment:
      ConnectionStrings__Metadata: "Host=postgres;Database=sluicebase;Username=sluicebase;Password=changeme"
      Oidc__Authority: "https://your-keycloak/realms/your-realm"
      Oidc__ClientId: "sluicebase"
      Oidc__ClientSecret: "your-client-secret"
      Permissions__Bootstrap__Admins__0: "admin@your-company.com"
    depends_on:
      - postgres

volumes:
  postgres-data:
```

### Run the container directly

```bash
docker run -p 8080:8080 \
  -e ConnectionStrings__Metadata="Host=...;Database=sluicebase;Username=...;Password=..." \
  -e Oidc__Authority="https://your-keycloak/realms/your-realm" \
  -e Oidc__ClientId="sluicebase" \
  -e Oidc__ClientSecret="your-client-secret" \
  ghcr.io/yeongjonglim/sluice-base:latest
```

The app is available at `http://localhost:8080`.

### Behind a reverse proxy

The container listens on HTTP only, so deploy it behind a reverse proxy (nginx, Caddy, Traefik, a Kubernetes ingress) that terminates TLS. SluiceBase builds its absolute URLs (the OIDC redirect URI, the MCP OAuth issuer and discovery documents, links MCP tools return) from the request, so the proxy has to pass the public address through:

1. **`ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`** on the container. ASP.NET Core then honours `X-Forwarded-Proto` and `X-Forwarded-For` from any proxy address. Without it every request looks like plain `http`, so the OIDC redirect URI becomes `http://…/signin-oidc` and sign-in fails. Since any sender is trusted, only the proxy should be able to reach port 8080.
2. **The proxy forwards the original `Host` header and sets `X-Forwarded-Proto`.** `X-Forwarded-Host` is not honoured, so the public hostname must arrive in `Host`. ingress-nginx does both by default. Plain nginx needs:
   ```nginx
   proxy_set_header Host $host;
   proxy_set_header X-Forwarded-Proto $scheme;
   proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
   ```

Users reaching SluiceBase at more than one hostname (for example an internal and an external one) each get URLs for the hostname they used.

## Environment variables

| Variable | Required | Default | Description |
|---|---|---|---|
| `ConnectionStrings__Metadata` | ✓ | — | PostgreSQL connection string for the SluiceBase metadata database |
| `Oidc__Authority` | ✓ | — | OIDC authority URL (e.g. `https://keycloak/realms/myrealm`) |
| `Oidc__ClientId` | ✓ | — | OIDC client ID |
| `Oidc__ClientSecret` | ✓ unless `Oidc__ClientAssertionFile` is set | — | OIDC client secret |
| `Oidc__ClientAssertionFile` | | — | Path to a token file used instead of a client secret. See [Signing in without a client secret](#signing-in-without-a-client-secret) |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | ✓ behind a proxy | `false` | Trust `X-Forwarded-Proto`/`X-Forwarded-For` from the TLS-terminating proxy — see [Behind a reverse proxy](#behind-a-reverse-proxy) |
| `Migrations__AutoApply` | | `true` | Apply pending DB migrations on startup |
| `Permissions__Bootstrap__Admins__0` | | — | Email of the first admin (granted full permissions on first login). Matched only against the IdP's `email` claim when `email_verified` is `true` |
| `Branding__AppName` | | `SluiceBase` | Application name shown in the UI |
| `Branding__PrimaryColor` | | `teal` | Mantine colour — see [supported values](#branding-colours) |
| `Branding__LogoUrl` | | — | URL to a custom logo image — see [using local files](#using-local-branding-files) |
| `Branding__FaviconUrl` | | — | URL to a custom favicon — see [using local files](#using-local-branding-files) |
| `Query__TimeoutSeconds` | | `30` | Maximum query execution time in seconds |
| `Auth__AbsoluteSessionHours` | | `24` | A browser session ends this many hours after sign-in, even while in use |
| `Mcp__Enabled` | | `true` | Enable the MCP server and its OAuth endpoints (see [Connecting AI tools](#connecting-ai-tools-mcp)) |
| `Mcp__ServerName` | | `sluicebase` | Client alias shown in connect snippets (letters, digits, `-`, `_`; falls back to `sluicebase` if invalid) |
| `Mcp__AccessTokenMinutes` | | `60` | Lifetime of an MCP access token in minutes |
| `Mcp__RefreshTokenDays` | | `30` | Lifetime of an MCP refresh token in days |
| `Mcp__MaxGrantDays` | | `90` | Days after sign-in when an MCP client's tokens stop working however often it refreshes; the client then signs in again |
| `Mcp__AuthCodeSeconds` | | `120` | Lifetime of an MCP OAuth authorization code in seconds |
| `Mcp__Clients__N__ClientId`, `__Name`, `__RedirectUris__M` | | _(empty)_ | Pre-registered public MCP clients (PKCE, no secret) for tools without CIMD support. Their redirect URIs are trusted as configured and skip the consent screen (see [Sign-in and consent](#sign-in-and-consent)) |

### Branding colours

`Branding__PrimaryColor` accepts any Mantine built-in colour name:

`dark` `gray` `red` `pink` `grape` `violet` `indigo` `blue` `cyan` `teal` `green` `lime` `yellow` `orange`

### Using local branding files

Mount a directory into `/app/wwwroot/branding/` inside the container and set `LogoUrl`/`FaviconUrl` to the corresponding relative paths. The files are served natively as static assets.

```yaml
# docker-compose.yml
services:
  app:
    image: ghcr.io/yeongjonglim/sluice-base:latest
    volumes:
      - ./branding:/app/wwwroot/branding:ro
    environment:
      - Branding__LogoUrl=/branding/logo.png
      - Branding__FaviconUrl=/branding/favicon.ico
```

Place `logo.png` and `favicon.ico` in a local `./branding/` directory. Both `LogoUrl` and `FaviconUrl` also accept remote `http(s)://` URLs if the assets are hosted externally — in that case no volume mount is needed.

## Database migrations

Migrations are applied automatically on startup by default. Set `Migrations__AutoApply=false` to disable this behaviour.

To apply migrations manually using the .NET CLI:

```bash
dotnet ef database update \
  --project src/SluiceBase.Api \
  --connection "Host=...;Database=sluicebase;Username=...;Password=..."
```

## OIDC setup

Register a **confidential** OIDC client with these settings:

| Setting | Value |
|---|---|
| Client type | Confidential (authorization code + PKCE) |
| Redirect URI | `https://your-domain/signin-oidc` |
| Post-logout redirect URI | `https://your-domain/signout-callback-oidc` |
| Scopes | `openid`, `profile`, `email` |

The ID token must include the `sub`, `email`, and `name` claims.

**Keycloak:** create a realm, add a client with the settings above, and point `Oidc__Authority` to `https://your-keycloak/realms/your-realm`.

### Signing in without a client secret

On Kubernetes, SluiceBase can authenticate to the OIDC provider with the pod's own service account token, so there is no client secret to store or rotate. Set `Oidc__ClientAssertionFile` to the token's path and leave `Oidc__ClientSecret` unset; SluiceBase won't start with both. It sends the token as a standard `client_assertion` ([RFC 7523](https://www.rfc-editor.org/rfc/rfc7523)) and re-reads the file each time, so rotated tokens are picked up.

The provider must be able to map an external token to your client. Entra ID and Keycloak 26.7+ can. Signing with your own key (`private_key_jwt`) isn't supported, nor are managed identities on hosts that provide no token file, such as Azure App Service.

Mount a token with the audience your provider expects:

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
              audience: api://AzureADTokenExchange # Entra ID; for Keycloak, the realm issuer URL
              expirationSeconds: 3600
```

**Entra ID (workload identity):** on the app registration used for sign-in, open **Certificates & secrets → Federated credentials** and add a credential with:

| Field | Value |
|---|---|
| Issuer | The cluster's OIDC issuer URL, which Entra must be able to reach |
| Subject | `system:serviceaccount:<namespace>:sluicebase` |
| Audience | `api://AzureADTokenExchange` (US Government: `api://AzureADTokenExchangeUSGov`, China: `api://AzureADTokenExchangeChina`) |

The AKS workload identity webhook isn't needed, because the pod mounts the token itself.

**Keycloak 26.7+** (26.6 rejects the `client_id` SluiceBase sends alongside the token):

1. Add a **Kubernetes** identity provider to the realm. On a managed cluster with its own issuer (AKS, EKS, GKE), set the issuer discovery URL; the default only matches the in-cluster issuer `https://kubernetes.default.svc.cluster.local`. Keycloak must be able to reach the issuer's discovery and key endpoints.
2. On the client's **Credentials** tab, set the client authenticator to **Signed JWT - Federated**, and enter that provider's alias and the federated subject `system:serviceaccount:<namespace>:sluicebase`.
3. In the pod spec, set the token's audience to the realm issuer URL (`https://your-keycloak/realms/your-realm`) and keep its lifetime at 3600 seconds or less.
4. In a realm created before the upgrade, duplicate the built-in client authentication flow, add **Signed JWT - Federated** to the copy as an alternative step, and bind the copy as the realm's client authentication flow.

See the [Keycloak guide](https://www.keycloak.org/docs/latest/server_admin/#_identity_broker_kubernetes) for details.

## Connecting AI tools (MCP)

SluiceBase exposes a [Model Context Protocol](https://modelcontextprotocol.io) server so AI coding tools (Claude Code, Codex) can list databases, browse schema, and run read-only queries **as the authenticated user** — reusing the same per-database permissions, sensitive-column screening, and audit logging as the web UI.

The MCP endpoint is served at `https://your-domain/mcp` (streamable HTTP). Authentication uses OAuth 2.1: SluiceBase acts as the authorization server and brokers login to your existing OIDC provider, so users sign in with the **same login page they already use** — no extra credentials, and tokens are user-scoped and revocable. Users revoke a connected tool under **MCP connections** in the user menu; admins revoke all of a user's connections, or disable the account, from the Permissions page. Clients can also revoke their own tokens at `/mcp/oauth/revoke` (RFC 7009).

Signed-in users can also open **Connect AI tools** (the ✨ icon in the app header) for copy-ready, per-client setup snippets pre-filled with this instance's URL and server name.

### Claude Code

```bash
claude mcp add --transport http sluicebase https://your-domain/mcp
```

Then in Claude Code, run `/mcp`, select **sluicebase → Authenticate**. A browser opens to your OIDC provider's login page; after signing in you're returned to the client and the tools become available.

### Codex

Add a remote MCP server pointing at the same URL in your Codex MCP configuration:

```toml
[mcp_servers.sluicebase]
transport = "http"
url = "https://your-domain/mcp"
```

Codex runs the same OAuth flow on first use.

### Tools

| Tool | Description |
|---|---|
| `list_databases` | Lists the databases the user can query, grouped by server |
| `get_schema` | Returns a database's table/column schema (sensitive columns flagged) |
| `run_query` | Executes a read-only SQL query (subject to the user's `query:execute` permission, sensitive-column blocking, and audit logging — MCP-origin queries are tagged in the history) |
| `submit_update_request` | Submits write SQL for human review (requires `update:submit`); returns a link to the request |
| `list_update_requests` | Lists update requests on databases the user can see, optionally filtered by database or status |
| `get_update_request` | Returns one update request's detail and event history |
| `cancel_update_request` | Withdraws a Pending or Approved request the user submitted themselves, with a note |
| `preview_update_request` | Runs a request's SQL with the write credential in a transaction that is always rolled back and returns its before/after result sets; allowed for the submitter or anyone who can approve or execute on the database. Results aren't saved on the request, so agents show them inline as a before/after comparison. Not read-only: rollback doesn't undo sequence increments, `NOTIFY` or calls to other systems |

Agents can never approve, reject, or execute an update request — those steps stay with a human in the app.

Set `Mcp__Enabled=false` to disable the MCP server and its OAuth endpoints entirely.

### Sign-in and consent

There is no client self-registration. How SluiceBase treats a client depends on where it sends the sign-in result:

- **Localhost callbacks (Claude Code, Codex, VS Code, MCP Inspector).** The redirect URI is `http://localhost`, `http://127.0.0.1` or `http://[::1]` on any port, so the random port a tool picks per sign-in is accepted. The code can only reach the user's own machine and PKCE ties it to the tool that asked, so any `client_id` is accepted as given: nothing is fetched and nothing needs configuring. This works on networks with no outbound access.
- **CIMD (Client ID Metadata Documents)**, for web and app callbacks. The `client_id` is an `https://` URL pointing at the tool's own metadata document. SluiceBase fetches it at sign-in and on token refresh, validates it, and caches it per its `Cache-Control` (5 minutes to 24 hours). This needs direct outbound HTTPS from SluiceBase to the tool's domain (for example `claude.ai` or `chatgpt.com`); it can't go through a proxy, and an egress allowlist has to allow the whole domain since HTTPS hides the path. Private, loopback and link-local targets are refused. NAT64-only egress (IPv6 hosts reaching IPv4 through `64:ff9b::/96`) isn't supported either: those addresses are refused as non-public.
- **Configured clients.** For tools without CIMD, or to serve a web or app callback without outbound access, an operator pre-registers a public client (PKCE, no secret) with `Mcp__Clients__N__ClientId`, `__Name` and `__RedirectUris__M`. Its redirect URIs are trusted as configured, and a configured `ClientId` also takes precedence over the localhost rule, so an operator can pin which callbacks it may use.

**Consent.** After signing in, the user sees a consent screen, with the verified domain of the tool, only when a CIMD client's callback is not loopback (for example claude.ai or ChatGPT on the web). Loopback callbacks (Claude Code, Codex, VS Code, MCP Inspector) and configured clients go straight through. If a user didn't start the connection themselves, they choose **Deny**.

**Issuer.** The OAuth issuer, the `iss` parameter returned on authorization responses and the discovery documents all use the address the client reached SluiceBase at, so the proxy must pass it through (see [Behind a reverse proxy](#behind-a-reverse-proxy)).

| Tool | Support |
|---|---|
| Claude Code, Codex | Localhost callback: works with no outbound access or configuration |
| VS Code, GitHub Copilot in VS Code | Localhost callback (VS Code 1.106+; Copilot inferred from VS Code) |
| MCP Inspector | Localhost callback; the web Inspector needs a client ID, which entering any metadata URL under **Client Settings → Client ID Metadata Document** supplies (it isn't fetched) |
| claude.ai, Claude Desktop, ChatGPT | CIMD with a web callback: SluiceBase must reach the vendor's domain, and the vendor's servers must reach SluiceBase, so these don't suit isolated networks |
| Cursor | Not supported out of the box (no CIMD yet); add a configured client |

**Cursor.** Add a configured client with redirect URI `cursor://anysphere.cursor-mcp/oauth/callback`, then have users set that client id in Cursor's `mcp.json`.

**Upgrading.** Self-registration was removed, so existing MCP connections must sign in again once. Localhost tools such as Claude Code need nothing else.

## Development setup

SluiceBase uses [.NET Aspire](https://learn.microsoft.com/en-us/dotnet/aspire/) to orchestrate all services locally, including Keycloak and PostgreSQL.

**Prerequisites:** .NET 11 SDK, Node.js 24, Docker. The AppHost resolves the Aspire dashboard and orchestrator from the [Aspire CLI](https://get.aspire.dev) bundle; if `aspire` is not on your `PATH`, the build fetches the matching CLI through `dnx`.

```bash
git clone https://github.com/yeongjonglim/sluice-base.git
cd sluice-base

dotnet run --project src/AppHost
```

The Aspire dashboard opens at `https://localhost:15888`. Once all services are healthy, use the **Seed Server Registry** command on the Metadata database resource to populate sample target databases.

The local stack runs behind a YARP gateway at `https://localhost:5443` (Keycloak login, the SPA, and the API are all reached through it). Dev users are seeded in Keycloak: `alice@example.com` / `dev` (bootstrap admin) and `bob@example.com` / `dev`.

### Testing the MCP server locally

The MCP endpoint is served through the gateway at **`https://localhost:5443/mcp`**.

1. Trust the dev HTTPS certificate so an MCP client accepts the `localhost` TLS connection:

   ```bash
   dotnet dev-certs https --trust
   ```

2. Start the stack (`dotnet run --project src/AppHost`) and run the **Seed Server Registry** command from the dashboard.

3. Sign in to `https://localhost:5443` once as `alice@example.com` / `dev` to bootstrap the admin user. Alice has `server:manage`, so `list_databases` works immediately. To exercise the permission path with a non-admin, sign in as `bob@example.com` and grant him `query:execute` on a database via the **Access** admin page.

4. Connect a client:

   **MCP Inspector** (quickest way to drive the OAuth flow and check tool schemas): the AppHost can run it as the `mcp-inspector` resource, pointed at the gateway and trusting the dev certificate. It's off by default; start the AppHost with `dotnet run --project src/AppHost -- McpInspector:Enabled=true` (or set `McpInspector:Enabled` to `true` in the AppHost's user secrets to keep it on). Open it from the Aspire dashboard, then under **Client settings → OAuth Client ID Metadata Document** enable **Use Client ID Metadata Document** and paste any metadata URL, such as MCPJam's `https://www.mcpjam.com/.well-known/oauth/client-metadata.json`, and switch on the `gateway` server. Its callback is on localhost, so SluiceBase uses the URL only as the client ID and never fetches it. **Connection Info** shows the negotiated protocol, capabilities and OAuth details, and each tool shows schema portability warnings.

   To use the dev configured client instead, run the Inspector's CLI or TUI, which can pin the callback: `--client-id sluicebase-dev --callback-url http://127.0.0.1:43123/callback`.

   **Claude Code:**

   ```bash
   claude mcp add --transport http sluicebase https://localhost:5443/mcp
   ```

   Then run `/mcp`, select **sluicebase → Authenticate**, and sign in via the Keycloak page. Claude Code runs on Node, which doesn't use the macOS keychain, so trusting the dev certificate isn't enough: export it and start Claude Code with `NODE_EXTRA_CA_CERTS` set, or sign-in fails with "unable to verify the first certificate":

   ```bash
   echo | openssl s_client -connect localhost:5443 -servername localhost 2>/dev/null \
     | openssl x509 -out ~/.aspnet/https/localhost.pem
   NODE_EXTRA_CA_CERTS=~/.aspnet/https/localhost.pem claude
   ```

5. Smoke-test the OAuth discovery without a client (no auth required):

   ```bash
   curl -k https://localhost:5443/.well-known/oauth-protected-resource
   curl -k -i https://localhost:5443/mcp   # expect 401 + WWW-Authenticate: Bearer resource_metadata=...
   ```

The OAuth + tool round-trip is also covered by the integration tests:

```bash
dotnet test tests/IntegrationTests --filter "McpTokenServiceTests|OAuthFlowTests|OAuthMetadataTests|McpToolsTests"
```

## License

[MIT](LICENSE)
