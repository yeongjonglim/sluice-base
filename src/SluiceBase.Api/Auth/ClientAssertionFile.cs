using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace SluiceBase.Api.Auth;

// Authenticates to the OIDC provider with a platform-issued token (RFC 7523) instead of a client secret.
internal sealed class ClientAssertionFile
{
    private const string PathKey = "Oidc:ClientAssertionFile";
    private const string SecretKey = "Oidc:ClientSecret";
    private const string JwtBearerAssertionType = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";

    private readonly string _path;

    private ClientAssertionFile(string path) => _path = path;

    public static ClientAssertionFile? FromConfiguration(IConfiguration config)
    {
        var path = config[PathKey];
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(config[SecretKey]))
        {
            throw new InvalidOperationException($"Set either {PathKey} or {SecretKey}, not both.");
        }

        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"{PathKey} points to '{path}', which is not an existing file.");
        }

        return new ClientAssertionFile(path);
    }

    public async Task ApplyAsync(OpenIdConnectMessage message, CancellationToken ct)
    {
        // Read every time: the platform replaces the token in place before it expires.
        var token = (await File.ReadAllTextAsync(_path, ct)).Trim();
        if (token.Length == 0)
        {
            throw new InvalidOperationException($"The {PathKey} file '{_path}' is empty.");
        }

        message.ClientAssertionType = JwtBearerAssertionType;
        message.ClientAssertion = token;
        // Null removes the parameter; an unset secret is "" in appsettings.json and would be sent as an empty one.
        message.ClientSecret = null;
    }
}
