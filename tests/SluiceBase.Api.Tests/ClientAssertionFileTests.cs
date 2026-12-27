using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using SluiceBase.Api.Auth;

namespace SluiceBase.Api.Tests;

public sealed class ClientAssertionFileTests : IDisposable
{
    private const string JwtBearer = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();

    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public async Task CodeExchange_SendsTheTokenInsteadOfASecret()
    {
        var options = BuildOptions(WriteToken("token-1\n"), clientSecret: "");

        var request = await RedeemCodeAsync(options);

        Assert.Equal(JwtBearer, request.ClientAssertionType);
        Assert.Equal("token-1", request.ClientAssertion);
        Assert.False(request.Parameters.ContainsKey("client_secret"));
    }

    [Fact]
    public async Task PushedAuthorization_SendsTheTokenAndHandlesClientAuthentication()
    {
        var options = BuildOptions(WriteToken("token-1\n"), clientSecret: "");

        var context = await PushAsync(options);

        Assert.True(context.HandledClientAuthentication);
        Assert.Equal(JwtBearer, context.ProtocolMessage.ClientAssertionType);
        Assert.Equal("token-1", context.ProtocolMessage.ClientAssertion);
        Assert.False(context.ProtocolMessage.Parameters.ContainsKey("client_secret"));
    }

    [Fact]
    public async Task CodeExchange_ReadsTheFileAgainForEachRequest()
    {
        var options = BuildOptions(WriteToken("token-1"), clientSecret: null);
        var first = await RedeemCodeAsync(options);

        WriteToken("token-2");
        var second = await RedeemCodeAsync(options);

        Assert.Equal("token-1", first.ClientAssertion);
        Assert.Equal("token-2", second.ClientAssertion);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public async Task ClientSecretOnly_SendsNoAssertion(string? assertionFile)
    {
        var options = BuildOptions(assertionFile, clientSecret: "s3cret");

        var request = await RedeemCodeAsync(options);
        var pushContext = await PushAsync(options);

        Assert.Equal("s3cret", request.ClientSecret);
        Assert.Null(request.ClientAssertion);
        Assert.Null(request.ClientAssertionType);
        Assert.False(pushContext.HandledClientAuthentication);
        Assert.Null(pushContext.ProtocolMessage.ClientAssertion);
    }

    [Fact]
    public void Startup_FailsWhenBothAreSet()
    {
        var builder = CreateBuilder(WriteToken("token-1"), clientSecret: "s3cret");

        var ex = Assert.Throws<InvalidOperationException>(() => builder.AddSluiceBaseAuth());

        Assert.Contains("Oidc:ClientAssertionFile", ex.Message);
        Assert.Contains("Oidc:ClientSecret", ex.Message);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("")]
    public void Startup_FailsWhenThePathIsNotAFile(string name)
    {
        var path = Path.Combine(_directory.FullName, name);
        var builder = CreateBuilder(path, clientSecret: null);

        var ex = Assert.Throws<InvalidOperationException>(() => builder.AddSluiceBaseAuth());

        Assert.Contains(path, ex.Message);
    }

    [Fact]
    public async Task CodeExchange_FailsWhenTheFileIsEmpty()
    {
        var path = WriteToken("token-1");
        var options = BuildOptions(path, clientSecret: null);
        WriteToken("\n");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => RedeemCodeAsync(options));

        Assert.Contains(path, ex.Message);
    }

    private string WriteToken(string content)
    {
        var path = Path.Combine(_directory.FullName, "token");
        File.WriteAllText(path, content);
        return path;
    }

    private static HostApplicationBuilder CreateBuilder(string? assertionFile, string? clientSecret)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Oidc:Authority"] = "https://idp.example",
            ["Oidc:ClientId"] = "sluicebase",
            ["Oidc:ClientSecret"] = clientSecret,
            ["Oidc:ClientAssertionFile"] = assertionFile,
        });
        return builder;
    }

    private static OpenIdConnectOptions BuildOptions(string? assertionFile, string? clientSecret)
    {
        var builder = CreateBuilder(assertionFile, clientSecret);
        builder.AddSluiceBaseAuth();
        using var host = builder.Build();
        return host.Services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>()
            .Get(OpenIdConnectDefaults.AuthenticationScheme);
    }

    private static AuthenticationScheme Scheme { get; } =
        new(OpenIdConnectDefaults.AuthenticationScheme, null, typeof(OpenIdConnectHandler));

    private static async Task<OpenIdConnectMessage> RedeemCodeAsync(OpenIdConnectOptions options)
    {
        var context = new AuthorizationCodeReceivedContext(
            new DefaultHttpContext(), Scheme, options, new AuthenticationProperties())
        {
            // The handler builds the request this way before raising the event.
            TokenEndpointRequest = new OpenIdConnectMessage { ClientSecret = options.ClientSecret },
        };
        await options.Events.AuthorizationCodeReceived(context);
        return context.TokenEndpointRequest;
    }

    private static async Task<PushedAuthorizationContext> PushAsync(OpenIdConnectOptions options)
    {
        var context = new PushedAuthorizationContext(
            new DefaultHttpContext(), Scheme, options, new OpenIdConnectMessage(), new AuthenticationProperties());
        await options.Events.PushAuthorization(context);
        return context;
    }
}
