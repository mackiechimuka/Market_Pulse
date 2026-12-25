
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.IdentityModel.Tokens;

namespace MarketPulse.Api.Modules.Identity;

public class AccessTokenService : IAccessTokenService
{
    private readonly IConfiguration _configuration;

    private static readonly TimeSpan TokenLifetime =
        TimeSpan.FromMinutes(15);

    public AccessTokenService(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    public string CreateAccessToken(User user)
    {
        return CreateAccessToken(user, Array.Empty<OrganizationMembership>());
    }

    public string CreateAccessToken(
        User user,
        IEnumerable<OrganizationMembership> memberships)
    {
        var signingKey = _configuration["Jwt:SigningKey"]
            ?? throw new InvalidOperationException(
                "JWT signing key is not configured.");

        var key = new SymmetricSecurityKey(
            Convert.FromBase64String(signingKey));

        var credentials = new SigningCredentials(
            key,
            SecurityAlgorithms.HmacSha256);

        var now = DateTime.UtcNow;

        var claims = new List<Claim>
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new Claim(JwtRegisteredClaimNames.Email, user.Email),
            new Claim(
                JwtRegisteredClaimNames.Jti,
                Guid.NewGuid().ToString())
        };

        foreach (var membership in memberships.Where(x => x.IsActive))
        {
            claims.Add(new Claim(
                IdentityRoles.MembershipClaim,
                $"{membership.OrganizationId:N}:{membership.Role}"));
        }

        var token = new JwtSecurityToken(
            issuer: "MarketPulse.Api",
            audience: "MarketPulse.Client",
            claims: claims,
            notBefore: now,
            expires: now.Add(TokenLifetime),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
