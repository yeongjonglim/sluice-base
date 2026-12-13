using AppHost.Extensions;
using Aspire.Hosting.Yarp;
using Yarp.ReverseProxy.Configuration;

var builder = DistributedApplication.CreateBuilder(args);

var main = builder.AddPostgres("main-pg").WithHostPort(54321).WithDataVolume();

var metadataDb = main.AddDatabase("metadata-db");
var keycloakDb = main.AddDatabase("keycloak-db");

const string appDbName = "appdb";

var blueDbInstance = builder.AddPostgres("target-blue-pg")
    // Set the name of the default database to auto-create on container startup.
    .WithEnvironment("POSTGRES_DB", appDbName)
    // Mount the SQL scripts directory into the container so that the init scripts run.
    .WithBindMount("seed/blue", "/docker-entrypoint-initdb.d")
    .WithHostPort(55532)
    .WithDataVolume();

// Add the default database to the application model so that it can be referenced by other resources.
var blueDb = blueDbInstance.AddDatabase("blue-appdb", appDbName);

var greenDbInstance = builder.AddPostgres("target-green-pg")
    // Set the name of the default database to auto-create on container startup.
    .WithEnvironment("POSTGRES_DB", appDbName)
    // Mount the SQL scripts directory into the container so that the init scripts run.
    .WithBindMount("seed/green", "/docker-entrypoint-initdb.d")
    .WithHostPort(55533)
    .WithDataVolume();

// Add the default database to the application model so that it can be referenced by other resources.
var greenDb = greenDbInstance.AddDatabase("green-appdb", appDbName);

var keycloak = builder.AddKeycloak("keycloak", port: 9080)
    .WithRealmImport("seed/keycloak")
    .WithOtlpExporter()
    .WaitFor(keycloakDb)
    .WithPostgres(keycloakDb)
    // Keycloak's default Quarkus header limit (~20KB) causes HTTP 431 as ASP.NET Core OIDC
    // correlation/nonce cookies accumulate across abandoned auth flows and are never cleaned up.
    // Long-term fix: implement ITicketStore to store the auth ticket server-side (EF Core),
    // replacing the ever-growing cookie with a single small session ID reference.
    .WithEnvironment("QUARKUS_HTTP_LIMITS_MAX_HEADER_SIZE", "128K");

var web = builder.AddViteApp("web", "../frontend")
    .WithNpm(install: true)
    .WithHttpEndpoint(port: 5173);

var api = builder.AddDotnetProject("api", "../SluiceBase.Api/SluiceBase.Api.csproj")
    .WithReference(metadataDb, "Metadata").WaitFor(metadataDb)
    .WithEnvironment("Oidc__Authority",
        ReferenceExpression.Create($"{keycloak.GetEndpoint("http")}/realms/sluicebase"))
    .WithEnvironment("Oidc__ClientId", "sluicebase-app")
    .WithEnvironment("Oidc__ClientSecret", "dev-secret")
    .WithEnvironment("Frontend__BaseUrl", web.GetEndpoint("http"))
    // Example override for the client alias shown in the Connect AI tools snippets.
    // Operators set Mcp__ServerName per instance; defaults to "sluicebase" if unset.
    .WithEnvironment("Mcp__ServerName", "db-local")
    // Test-only: lets the CIMD fetcher reach loopback stubs. The API refuses to start with this outside Development.
    .WithEnvironment("Mcp__Cimd__AllowLoopbackForTesting", "true")
    .WithEnvironment("Mcp__Clients__0__ClientId", "sluicebase-dev")
    .WithEnvironment("Mcp__Clients__0__Name", "SluiceBase dev client")
    .WithEnvironment("Mcp__Clients__0__RedirectUris__0", "http://127.0.0.1:43123/callback");

var gateway = builder.AddYarp("gateway")
    .WithHostHttpsPort(5443)
    .WithReference(api)
    .WithReference(web)
    .WithConfiguration(cfg =>
    {
        var apiCluster = cfg.AddCluster(api.GetEndpoint("https"));
        cfg.AddRoute("/api/{**rest}", apiCluster);
        cfg.AddRoute("/login", apiCluster);
        cfg.AddRoute("/logout", apiCluster);
        cfg.AddRoute("/signin-oidc", apiCluster);
        cfg.AddRoute("/signout-callback-oidc", apiCluster);
        cfg.AddRoute("/openapi/{**rest}", apiCluster);

        // MCP server + OAuth authorization-server endpoints live on the API.
        cfg.AddRoute("/mcp", apiCluster);
        cfg.AddRoute("/mcp/{**rest}", apiCluster);
        cfg.AddRoute("/.well-known/{**rest}", apiCluster);

        // Browser navigations carry Accept: text/html — route through the API
        // so BrandingHtmlMiddleware can inject __BRANDING__ into index.html.
        cfg.AddRoute("/{**rest}", apiCluster)
            .WithMatchHeaders([new RouteHeader
            {
                Name = "Accept",
                Values = ["text/html"],
                Mode = HeaderMatchMode.Contains,
            }])
            .WithOrder(100);

        // Everything else (JS, CSS, WebSocket/HMR, images) goes to Vite.
        var viteCluster = cfg.AddCluster(web.GetEndpoint("http"));
        cfg.AddRoute("/{**rest}", viteCluster).WithOrder(int.MaxValue);
    });

// Opt-in (McpInspector:Enabled=true): it downloads and runs a Node app, which neither everyday runs nor the
// integration tests need.
if (builder.ExecutionContext.IsRunMode && string.Equals(builder.Configuration["McpInspector:Enabled"], "true", StringComparison.OrdinalIgnoreCase))
{
    // Inspects the server through the gateway, where the OIDC sign-in, its cookies and the OAuth issuer live.
    // Inspector's proxy runs on Node, which does not read the OS trust store, so it is told to trust the dev cert.
    // The toolkit's default (0.17.2) crashes its proxy on recent Node, and v1 is deprecated. v2 signs in from its
    // own backend; SluiceBase has no dynamic client registration, so enable CIMD under Client settings first.
    var inspector = builder.AddMcpInspector("mcp-inspector", options => options.InspectorVersion = "2.13.0")
        .WithDeveloperCertificateTrust(trust: true);

    // YARP adds the gateway's https endpoint in a BeforeStart handler registered by AddYarp; handlers run in
    // registration order, so it exists when this one runs. Registering the server earlier would pick the http endpoint.
    builder.Eventing.Subscribe<BeforeStartEvent>((_, _) =>
    {
        inspector.WithMcpServer(gateway);
        return Task.CompletedTask;
    });
}

metadataDb.WithCommand(
    name: "seed-servers",
    displayName: "Seed Server Registry",
    executeCommand: context => DevServerSeed.SeedAsync(context, api, metadataDb, blueDb, greenDb),
    commandOptions: new CommandOptions
    {
        UpdateState = ctx => ctx.ResourceSnapshot.HealthStatus is Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy
            ? ResourceCommandState.Enabled
            : ResourceCommandState.Disabled,
        IconName = "DatabaseArrowDown",
        IconVariant = IconVariant.Filled,
        Description = "Inserts Blue and Green dev servers. Idempotent.",
        ConfirmationMessage = "Seed dev server records into the registry?",
    });

builder.Build().Run();