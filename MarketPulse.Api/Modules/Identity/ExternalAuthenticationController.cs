using System.Security.Claims;
using MarketPulse.Api.Modules.Tenancy;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace MarketPulse.Api.Modules.Identity;

[ApiController]
[EnableRateLimiting("identity")]
[Route("api/identity/external")]
public sealed class ExternalAuthenticationController : ControllerBase
{
    private const string ExternalScheme = "MarketPulse.External";
    private static readonly TimeSpan LinkLifetime = TimeSpan.FromMinutes(5);
    private readonly MarketPulseDbContext _dbContext;
    private readonly IAuthenticationSchemeProvider _schemes;
    private readonly IRefreshTokenService _refreshTokens;
    private readonly IAccessTokenService _accessTokens;
    private readonly IConfiguration _configuration;

    public ExternalAuthenticationController(
        MarketPulseDbContext dbContext,
        IAuthenticationSchemeProvider schemes,
        IRefreshTokenService refreshTokens,
        IAccessTokenService accessTokens,
        IConfiguration configuration)
    {
        _dbContext = dbContext;
        _schemes = schemes;
        _refreshTokens = refreshTokens;
        _accessTokens = accessTokens;
        _configuration = configuration;
    }

    [HttpGet("providers")]
    [AllowAnonymous]
    public async Task<IActionResult> Providers()
    {
        return Ok(new
        {
            google = await _schemes.GetSchemeAsync("Google") is not null,
            microsoft = await _schemes.GetSchemeAsync("Microsoft") is not null
        });
    }

    [HttpGet("linked")]
    [Authorize]
    public async Task<IActionResult> Linked(CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(IdentityRoles.GetUserId(User), out var userId))
            return Unauthorized();
        var user = await _dbContext.Users.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == userId && item.IsActive, cancellationToken);
        if (user is null) return Unauthorized();
        var providers = await _dbContext.ExternalIdentities.AsNoTracking()
            .Where(item => item.UserId == userId)
            .OrderBy(item => item.Provider)
            .Select(item => item.Provider)
            .ToListAsync(cancellationToken);
        return Ok(new
        {
            providers,
            canUnlink = !string.IsNullOrWhiteSpace(user.PasswordHash) || providers.Count > 1
        });
    }

    [HttpDelete("links/{provider}")]
    [Authorize]
    public async Task<IActionResult> Unlink(string provider, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(IdentityRoles.GetUserId(User), out var userId))
            return Unauthorized();
        var normalizedProvider = NormalizeProvider(provider);
        if (normalizedProvider is null) return BadRequest();

        var user = await _dbContext.Users.SingleOrDefaultAsync(
            item => item.Id == userId && item.IsActive, cancellationToken);
        if (user is null) return Unauthorized();
        var identity = await _dbContext.ExternalIdentities.SingleOrDefaultAsync(
            item => item.UserId == userId && item.Provider == normalizedProvider, cancellationToken);
        if (identity is null) return NotFound();

        var hasPassword = !string.IsNullOrWhiteSpace(user.PasswordHash);
        var hasOtherProvider = await _dbContext.ExternalIdentities.AnyAsync(
            item => item.UserId == userId && item.Id != identity.Id, cancellationToken);
        if (!hasPassword && !hasOtherProvider)
            return Conflict(new { message = "Add another sign-in method before removing this one." });

        _dbContext.ExternalIdentities.Remove(identity);
        await _dbContext.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [HttpGet("{provider}/login")]
    [AllowAnonymous]
    public async Task<IActionResult> Login(string provider)
    {
        var scheme = NormalizeProvider(provider);
        if (scheme is null || await _schemes.GetSchemeAsync(scheme) is null)
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { message = "This sign-in provider is not configured." });

        var properties = new AuthenticationProperties
        {
            RedirectUri = "/api/identity/external/complete"
        };
        properties.Items["mp:flow"] = "login";
        properties.Items["mp:provider"] = scheme;
        return Challenge(properties, scheme);
    }

    [HttpPost("{provider}/link")]
    [Authorize]
    public async Task<IActionResult> BeginLink(string provider, CancellationToken cancellationToken)
    {
        var scheme = NormalizeProvider(provider);
        if (scheme is null || await _schemes.GetSchemeAsync(scheme) is null)
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { message = "This sign-in provider is not configured." });

        if (!Guid.TryParse(IdentityRoles.GetUserId(User), out var userId))
            return Unauthorized();

        var rawToken = IdentitySecurity.CreateOpaqueToken();
        var now = DateTime.UtcNow;
        _dbContext.ExternalIdentityLinkSessions.Add(new ExternalIdentityLinkSession
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Provider = scheme,
            TokenHash = IdentitySecurity.HashToken(rawToken),
            CreatedAtUtc = now,
            ExpiresAtUtc = now.Add(LinkLifetime)
        });
        await _dbContext.SaveChangesAsync(cancellationToken);

        var apiBaseUrl = GetApiBaseUrl();
        return Ok(new
        {
            authorizationUrl = $"{apiBaseUrl}/api/identity/external/{scheme.ToLowerInvariant()}/link?token={Uri.EscapeDataString(rawToken)}"
        });
    }

    [HttpGet("{provider}/link")]
    [AllowAnonymous]
    public async Task<IActionResult> Link(string provider, [FromQuery] string token,
        CancellationToken cancellationToken)
    {
        var scheme = NormalizeProvider(provider);
        if (scheme is null || await _schemes.GetSchemeAsync(scheme) is null)
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { message = "This sign-in provider is not configured." });

        if (string.IsNullOrWhiteSpace(token))
            return BadRequest(new { message = "The account-link session is invalid." });

        var tokenHash = IdentitySecurity.HashToken(token);
        var session = await _dbContext.ExternalIdentityLinkSessions
            .SingleOrDefaultAsync(item => item.TokenHash == tokenHash &&
                                          item.Provider == scheme && item.UsedAtUtc == null &&
                                          item.ExpiresAtUtc > DateTime.UtcNow,
                cancellationToken);
        if (session is null)
            return BadRequest(new { message = "The account-link session is invalid or expired." });

        var properties = new AuthenticationProperties
        {
            RedirectUri = "/api/identity/external/complete"
        };
        properties.Items["mp:flow"] = "link";
        properties.Items["mp:provider"] = scheme;
        properties.Items["mp:link-token"] = token;
        return Challenge(properties, scheme);
    }

    [HttpGet("complete")]
    [AllowAnonymous]
    public async Task<IActionResult> Complete(CancellationToken cancellationToken)
    {
        var result = await HttpContext.AuthenticateAsync(ExternalScheme);
        if (!result.Succeeded || result.Principal is null)
            return RedirectToClient("/login?external=failed");

        var items = result.Properties?.Items;
        var provider = items is not null && items.TryGetValue("mp:provider", out var providerValue)
            ? providerValue
            : null;
        var flow = items is not null && items.TryGetValue("mp:flow", out var flowValue)
            ? flowValue
            : null;
        var subject = result.Principal.FindFirstValue("sub");
        if (NormalizeProvider(provider) is not string normalizedProvider ||
            string.IsNullOrWhiteSpace(subject))
        {
            await HttpContext.SignOutAsync(ExternalScheme);
            return RedirectToClient("/login?external=failed");
        }

        if (string.Equals(flow, "link", StringComparison.Ordinal))
        {
            var linked = await CompleteLinkAsync(
                normalizedProvider,
                subject,
                items is not null && items.TryGetValue("mp:link-token", out var linkToken)
                    ? linkToken
                    : null,
                cancellationToken);
            await HttpContext.SignOutAsync(ExternalScheme);
            return RedirectToClient(linked ? "/account-links?linked=1" : "/account-links?external=conflict");
        }

        var externalIdentity = await _dbContext.ExternalIdentities
            .Include(identity => identity.User)
            .SingleOrDefaultAsync(identity => identity.Provider == normalizedProvider &&
                                              identity.ProviderUserId == subject,
                cancellationToken);

        if (externalIdentity is not null)
        {
            var user = externalIdentity.User;
            if (!user.IsActive || !user.EmailVerified)
            {
                await HttpContext.SignOutAsync(ExternalScheme);
                return RedirectToClient("/login?external=unavailable");
            }

            await IssueRefreshCookieAsync(user.Id, cancellationToken);
            await HttpContext.SignOutAsync(ExternalScheme);
            return RedirectToClient("/login?external=success");
        }

        var email = IdentitySecurity.NormalizeEmail(
            result.Principal.FindFirstValue("email") ?? string.Empty);
        var verified = bool.TryParse(
            result.Principal.FindFirstValue("email_verified"), out var emailVerified) && emailVerified;
        if (string.IsNullOrWhiteSpace(email) || !verified ||
            !System.Net.Mail.MailAddress.TryCreate(email, out _))
        {
            await HttpContext.SignOutAsync(ExternalScheme);
            return RedirectToClient("/login?external=unverified-email");
        }

        var conflictingUser = await _dbContext.Users
            .SingleOrDefaultAsync(user => user.Email == email, cancellationToken);
        if (conflictingUser is not null)
        {
            await HttpContext.SignOutAsync(ExternalScheme);
            return RedirectToClient("/login?external=account-conflict");
        }

        var name = result.Principal.FindFirstValue("name")?.Trim();
        if (string.IsNullOrWhiteSpace(name))
            name = email.Split('@', 2)[0];
        var newUser = new User
        {
            Id = Guid.NewGuid(),
            FullName = name.Length > 200 ? name[..200] : name,
            Email = email,
            EmailVerified = true,
            IsActive = true,
            CreatedAtUtc = DateTime.UtcNow
        };
        _dbContext.Users.Add(newUser);
        _dbContext.ExternalIdentities.Add(new ExternalIdentity
        {
            Id = Guid.NewGuid(),
            UserId = newUser.Id,
            Provider = normalizedProvider,
            ProviderUserId = subject,
            CreatedAtUtc = DateTime.UtcNow
        });
        await _dbContext.SaveChangesAsync(cancellationToken);
        await IssueRefreshCookieAsync(newUser.Id, cancellationToken);
        await HttpContext.SignOutAsync(ExternalScheme);
        return RedirectToClient("/register?external=organization");
    }

    private async Task<bool> CompleteLinkAsync(
        string provider,
        string subject,
        string? rawToken,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(rawToken))
            return false;

        var tokenHash = IdentitySecurity.HashToken(rawToken);
        await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);
        var session = await _dbContext.ExternalIdentityLinkSessions
            .SingleOrDefaultAsync(item => item.TokenHash == tokenHash &&
                                          item.Provider == provider && item.UsedAtUtc == null &&
                                          item.ExpiresAtUtc > DateTime.UtcNow,
                cancellationToken);
        if (session is null)
            return false;
        var linkOwnerIsActive = await _dbContext.Users.AnyAsync(
            user => user.Id == session.UserId && user.IsActive && user.EmailVerified,
            cancellationToken);
        if (!linkOwnerIsActive)
            return false;

        var existing = await _dbContext.ExternalIdentities
            .SingleOrDefaultAsync(identity => identity.Provider == provider &&
                                              identity.ProviderUserId == subject,
                cancellationToken);
        if (existing is not null && existing.UserId != session.UserId)
            return false;

        var claimed = await _dbContext.ExternalIdentityLinkSessions
            .Where(item => item.Id == session.Id && item.UsedAtUtc == null &&
                           item.ExpiresAtUtc > DateTime.UtcNow)
            .ExecuteUpdateAsync(setters => setters.SetProperty(
                item => item.UsedAtUtc, DateTime.UtcNow), cancellationToken);
        if (claimed != 1)
            return false;

        if (existing is null)
        {
            _dbContext.ExternalIdentities.Add(new ExternalIdentity
            {
                Id = Guid.NewGuid(),
                UserId = session.UserId,
                Provider = provider,
                ProviderUserId = subject,
                CreatedAtUtc = DateTime.UtcNow
            });
        }

        session.UsedAtUtc = DateTime.UtcNow;
        await _dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private async Task IssueRefreshCookieAsync(Guid userId, CancellationToken cancellationToken)
    {
        var refreshToken = await _refreshTokens.CreateAsync(userId, cancellationToken: cancellationToken);
        Response.Cookies.Append("marketpulse_refresh", refreshToken, AuthCookieOptions.Refresh());
    }

    private string GetApiBaseUrl()
    {
        var configured = _configuration["Api:PublicBaseUrl"] ?? "https://localhost:7027";
        if (!Uri.TryCreate(configured, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo) ||
            uri.AbsolutePath != "/" || !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
            throw new InvalidOperationException("Api:PublicBaseUrl must be a valid HTTPS origin.");
        return uri.ToString().TrimEnd('/');
    }

    private IActionResult RedirectToClient(string relativePath)
    {
        var configured = _configuration["Client:BaseUrl"] ?? "https://localhost:7198";
        if (!Uri.TryCreate(configured, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo) ||
            uri.AbsolutePath != "/" || !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
            throw new InvalidOperationException("Client:BaseUrl must be a valid HTTPS origin.");
        return Redirect(new Uri(uri, relativePath).ToString());
    }

    private static string? NormalizeProvider(string? provider)
    {
        if (string.Equals(provider, "google", StringComparison.OrdinalIgnoreCase)) return "Google";
        if (string.Equals(provider, "microsoft", StringComparison.OrdinalIgnoreCase)) return "Microsoft";
        return null;
    }
}
