using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Authentication;
using SluiceBase.Api.Auth;
using SluiceBase.Api.Data;
using SluiceBase.Api.Endpoints;
using SluiceBase.Api.Extensions;
using SluiceBase.Api.Mcp;
using SluiceBase.Api.Mcp.Clients;
using SluiceBase.Api.Mcp.Tools;
using SluiceBase.Api.Middleware;
using SluiceBase.Api.Queries;
using SluiceBase.Api.Servers;
using SluiceBase.Api.Services;
using SluiceBase.Api.Targets;
using SluiceBase.Core.Branding;
using SluiceBase.Core.Targets;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.AddNpgsqlDbContext<AppDbContext>("Metadata",
    configureDbContextOptions: opt => { opt.UseSnakeCaseNamingConvention(); });

builder.Services.AddDataProtection()
    .PersistKeysToDbContext<AppDbContext>();

builder.AddSluiceBaseAuth();

builder.Services.Configure<BrandingOptions>(
    builder.Configuration.GetSection(BrandingOptions.SectionName));

builder.Services.AddAntiforgery(o =>
{
    o.HeaderName = AuthEndpoints.AntiforgeryHeaderName;
    // The HttpOnly half of the token pair. The request token goes in the readable XSRF-TOKEN cookie instead.
    o.Cookie.Name = "sb.antiforgery";
});

builder.Services.ConfigureHttpJsonOptions(options => { options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()); });

builder.Services.AddOpenApi(x =>
{
    // .NET 11 defaults to OpenAPI 3.2, which openapi-typescript (frontend schema.ts codegen) cannot read yet.
    x.OpenApiVersion = Microsoft.OpenApi.OpenApiSpecVersion.OpenApi3_1;
    x.MapVogenTypesInOpenApiTransformers();
    x.AddStringEnumSchemaTransformer();
    x.AddNullableArrayItemsSchemaTransformer();
});

builder.Services.AddSingleton<ITargetEngine, PostgresTargetEngine>();
builder.Services.AddSingleton<ITargetEngineRegistry, TargetEngineRegistry>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<IServerConnectionFactory, ServerConnectionFactory>();
builder.Services.AddScoped<ICatalogService, CatalogService>();
builder.Services.AddScoped<ISchemaService, SchemaService>();
builder.Services.AddScoped<IQueryService, QueryService>();
builder.Services.AddScoped<IUpdateRequestService, UpdateRequestService>();
builder.Services.AddScoped<SensitiveColumnGuard>();

builder.Services.Configure<McpOptions>(builder.Configuration.GetSection(McpOptions.SectionName));
builder.Services.AddScoped<IMcpTokenService, McpTokenService>();

var cimdAllowLoopback = builder.Configuration.GetValue<bool>(
    $"{McpOptions.SectionName}:{nameof(McpOptions.Cimd)}:{nameof(McpCimdOptions.AllowLoopbackForTesting)}");
if (cimdAllowLoopback && !builder.Environment.IsDevelopment())
{
    throw new InvalidOperationException(
        "Mcp:Cimd:AllowLoopbackForTesting is only permitted in the Development environment.");
}

var mcpEnabled = builder.Configuration.GetValue($"{McpOptions.SectionName}:Enabled", true);
if (mcpEnabled)
{
    // Serves /.well-known/oauth-protected-resource and its path-specific forms (RFC 9728) and writes
    // the 401's resource_metadata pointer, both from the request's origin. Tokens are validated by
    // the McpBearer scheme, which forwards its challenge here.
    builder.Services.AddAuthentication().AddMcp(options =>
    {
        options.ResourceMetadata = new ProtectedResourceMetadata { BearerMethodsSupported = ["header"] };
        options.Events.OnResourceMetadataRequest = context =>
        {
            context.ResourceMetadata!.AuthorizationServers = [context.HttpContext.Request.BaseUrl()];
            return Task.CompletedTask;
        };
    });

    builder.Services.AddCimdHttpClient(cimdAllowLoopback);
    builder.Services.AddSingleton<ICimdFetcher, CimdFetcher>();
    builder.Services.AddSingleton<ICimdClientSource, CimdClientSource>();
    builder.Services.AddSingleton<IMcpClientResolver, McpClientResolver>();

    builder.Services.AddMcpServer(options =>
        {
            // House rule surfaced to every client session up front. Best-effort deterrence:
            // the actual boundary is SensitiveColumnGuard (server-side, hard-rejects + logs).
            options.ServerInstructions =
                "Sensitive columns are enforced server-side. If run_query reports " +
                "'sensitive_columns_blocked', re-run the query without the named columns — do not " +
                "try to work around the restriction (SELECT *, aliases, casts, row-serialization, or " +
                "resubmitting); it cannot be bypassed from here. Write access is request-only: use " +
                "submit_update_request to propose changes for human review, then preview_update_request once " +
                "(it runs the SQL and rolls it back) and show its rows inline as a before/after comparison — " +
                "preview results are not saved on the request's page. You cannot approve or execute update " +
                "requests. Update SQL runs inside a system-managed transaction — never " +
                "include BEGIN/COMMIT/ROLLBACK. submit_update_request returns a 'url' to the request's " +
                "page; present it to the user as a clickable link.";
        })
        .WithHttpTransport()
        .WithTools<DatabaseTools>()
        .WithTools<UpdateTools>();
}

// Register the "vite" HttpClient used by BrandingHtmlMiddleware in dev.
if (builder.Environment.IsDevelopment())
{
    var viteBaseUrl = builder.Configuration["Frontend:BaseUrl"] ?? "http://localhost:5173";
    var viteClientBuilder = builder.Services.AddHttpClient("vite");
    viteClientBuilder.ConfigureHttpClient(c => c.BaseAddress = new Uri(viteBaseUrl));
}

var app = builder.Build();

if (builder.Configuration.GetValue("Migrations:AutoApply", true)
    && builder.Configuration.GetConnectionString("Metadata") is not null)
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.MigrateAsync();
}

if (mcpEnabled)
{
    var mcpLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger<McpOptions>();
    var mcpOptions = app.Services.GetRequiredService<IOptions<McpOptions>>().Value;

    // Logs any misconfigured Mcp:Clients entry at boot instead of on the first sign-in.
    mcpOptions.GetValidatedClients(mcpLogger);
}

app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost,
});

app.UseMiddleware<SecurityHeadersMiddleware>();
if (!builder.Environment.IsDevelopment())
{
    app.UseHsts();
}

if (!builder.Environment.IsDevelopment())
{
    app.UseStaticFiles();
}

app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
app.UseMiddleware<ApiAntiforgeryMiddleware>();

if (builder.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapDefaultEndpoints();
app.MapAllEndpoints();
if (mcpEnabled)
{
    app.MapMcp("/mcp").RequireAuthorization(McpBearerAuthenticationHandler.SchemeName);
}

// Terminal handler: inject branding into index.html for all non-API GET requests.
// In dev: fetches index.html from the Vite dev server and injects branding.
// In prod: reads wwwroot/index.html from disk and injects branding.
app.UseMiddleware<BrandingHtmlMiddleware>();

app.Run();