using System.Security.Cryptography;
using System.Text;

namespace MarketPulse.Api.Modules.Identity;

public static class IdentitySecurity
{
    public static string CreateOpaqueToken()
    {
        return Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static string HashToken(string token)
    {
        return Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    public static string NormalizeEmail(string email)
    {
        return email.Trim().ToLowerInvariant();
    }

    public static string ClientLink(IConfiguration configuration, string pathAndQuery)
    {
        var configured = configuration["Client:BaseUrl"] ?? "https://localhost:7198";
        if (!Uri.TryCreate(configured, UriKind.Absolute, out var clientUri) ||
            clientUri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(clientUri.UserInfo) ||
            clientUri.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(clientUri.Query) ||
            !string.IsNullOrEmpty(clientUri.Fragment))
            throw new InvalidOperationException("Client:BaseUrl must be a valid HTTPS origin.");
        return new Uri(clientUri, pathAndQuery).ToString();
    }
}
