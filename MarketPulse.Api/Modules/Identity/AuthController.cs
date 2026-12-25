
using MarketPulse.Api.Modules.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MarketPulse.Api.Modules.Identity;

[ApiController]
[EnableRateLimiting("identity")]
[Route("api/identity/auth")]
public class AuthController : ControllerBase
{
    private readonly MarketPulseDbContext _dbContext;
    private readonly IPasswordService _passwordService;
    private readonly IAccessTokenService _accessTokenService;
    private readonly IRefreshTokenService _refreshTokenService;
    private readonly IEmailVerificationService _emailVerificationService;
    private readonly IConfiguration _configuration;

    public AuthController(
        MarketPulseDbContext dbContext,
        IPasswordService passwordService,
        IAccessTokenService accessTokenService,
        IRefreshTokenService refreshTokenService,
        IEmailVerificationService emailVerificationService,
        IConfiguration configuration)
    {
        _dbContext = dbContext;
        _passwordService = passwordService;
        _accessTokenService = accessTokenService;
        _refreshTokenService = refreshTokenService;
        _emailVerificationService = emailVerificationService;
        _configuration = configuration;
    }

    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<IActionResult> Login(
        [FromBody] LoginRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Email) ||
            string.IsNullOrWhiteSpace(request.Password))
        {
            return BadRequest(new
            {
                message = "Email and password are required."
            });
        }

        var normalizedEmail = IdentitySecurity.NormalizeEmail(request.Email);

        var user = await _dbContext.Users
            .SingleOrDefaultAsync(
                x => x.Email == normalizedEmail,
                cancellationToken);

        if (user is null ||
            !user.IsActive ||
            !_passwordService.VerifyPassword(user, request.Password))
        {
            return Unauthorized(new
            {
                message = "Invalid email or password."
            });
        }

        if (!user.EmailVerified)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                message = "Please verify your email before signing in."
            });
        }

        var memberships = await GetActiveMembershipsAsync(user.Id, cancellationToken);
        var accessToken = _accessTokenService.CreateAccessToken(user, memberships);

        var refreshToken = await _refreshTokenService.CreateAsync(
            user.Id,
            request.RememberMe,
            cancellationToken);

        Response.Cookies.Append(
            "marketpulse_refresh",
            refreshToken,
            AuthCookieOptions.Refresh(request.RememberMe));

        return Ok(CreateSessionResponse(accessToken, memberships));
    }


    [HttpPost("refresh")]
    [AllowAnonymous]
    public async Task<IActionResult> Refresh(
        CancellationToken cancellationToken)
    {
        if (!HasTrustedOrigin())
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
        message = "Request origin is not allowed."
            });
        }

        if (!Request.Cookies.TryGetValue(
                "marketpulse_refresh",
                out var currentRefreshToken) ||
            string.IsNullOrWhiteSpace(currentRefreshToken))
        {
            return Unauthorized(new
            {
                message = "A refresh token is required. Please sign in again."
            });
        }

        var rotated = await _refreshTokenService.RotateAsync(
            currentRefreshToken,
            cancellationToken);

        if (rotated is null)
        {
            Response.Cookies.Delete(
                "marketpulse_refresh",
                new CookieOptions
                {
                    Secure = true,
                    HttpOnly = true,
                    SameSite = SameSiteMode.Strict,
                    Path = "/api/identity/auth"
                });

            return Unauthorized(new
            {
                message = "Your session has expired or is invalid. Please sign in again."
            });
        }

        var user = await _dbContext.Users
            .SingleOrDefaultAsync(
                x => x.Id == rotated.Value.UserId && x.IsActive && x.EmailVerified,
                cancellationToken);

        if (user is null)
        {
            await _refreshTokenService.RevokeAsync(
                rotated.Value.NewToken,
                cancellationToken);

            Response.Cookies.Delete(
                "marketpulse_refresh",
                new CookieOptions
                {
                    Secure = true,
                    HttpOnly = true,
                    SameSite = SameSiteMode.Strict,
                    Path = "/api/identity/auth"
                });

            return Unauthorized(new
            {
                message = "Your account is unavailable. Please sign in again."
            });
        }

        var memberships = await GetActiveMembershipsAsync(user.Id, cancellationToken);
        var accessToken = _accessTokenService.CreateAccessToken(user, memberships);

        Response.Cookies.Append(
            "marketpulse_refresh",
            rotated.Value.NewToken,
            AuthCookieOptions.Refresh(rotated.Value.IsPersistent));

        return Ok(CreateSessionResponse(accessToken, memberships));
    }


    [HttpPost("logout")]
    [AllowAnonymous]
    public async Task<IActionResult> Logout(
        CancellationToken cancellationToken)
    {
        if (!HasTrustedOrigin())
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                message = "Request origin is not allowed."
            });
        }  

        if (Request.Cookies.TryGetValue(
                "marketpulse_refresh",
                out var refreshToken) &&
            !string.IsNullOrWhiteSpace(refreshToken))
        {
            await _refreshTokenService.RevokeAsync(
                refreshToken,
                cancellationToken);
        }

        Response.Cookies.Delete(
            "marketpulse_refresh",
            new CookieOptions
            {
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.Strict,
                Path = "/api/identity/auth"
            });

        return Ok(new
        {
            message = "You have been signed out."
        });
    }

    [HttpPost("register")]
    [AllowAnonymous]
public async Task<IActionResult> Register(
    [FromBody] RegisterRequest request,
    CancellationToken cancellationToken)
{
    var fullName = request.FullName.Trim();
    var email = request.Email.Trim().ToLowerInvariant();
    var organizationName = request.OrganizationName.Trim();

    if (string.IsNullOrWhiteSpace(fullName) ||
        string.IsNullOrWhiteSpace(email) ||
        string.IsNullOrWhiteSpace(organizationName) ||
        string.IsNullOrWhiteSpace(request.Password))
    {
        return BadRequest(new
        {
            message = "All fields are required."
        });
    }

    if (fullName.Length > 200 ||
        email.Length > 320 ||
        organizationName.Length > 200)
    {
        return BadRequest(new
        {
            message = "One or more fields exceed the allowed length."
        });
    }

    if (request.Password.Length < 8)
    {
        return BadRequest(new
        {
            message = "Password must contain at least 8 characters."
        });
    }

    if (!System.Net.Mail.MailAddress.TryCreate(email, out var address) ||
        !string.Equals(address.Address, email, StringComparison.OrdinalIgnoreCase))
    {
        return BadRequest(new
        {
            message = "Enter a valid email address."
        });
    }

    var emailExists = await _dbContext.Users
        .AnyAsync(u => u.Email == email, cancellationToken);

    if (emailExists)
    {
        return Conflict(new
        {
            message = "An account with this email already exists."
        });
    }

    var slugBase = System.Text.RegularExpressions.Regex
        .Replace(organizationName.ToLowerInvariant(), @"[^a-z0-9]+", "-")
        .Trim('-');

    if (string.IsNullOrWhiteSpace(slugBase))
    {
        return BadRequest(new
        {
            message = "Choose an organization name containing letters or numbers."
        });
    }

    slugBase = slugBase.Length > 80
        ? slugBase[..80].TrimEnd('-')
        : slugBase;

    var slug = slugBase;
    var suffix = 2;

    while (await _dbContext.Organizations
        .AnyAsync(o => o.Slug == slug, cancellationToken))
    {
        var suffixText = $"-{suffix++}";
        var baseLength = Math.Min(slugBase.Length, 100 - suffixText.Length);
        slug = $"{slugBase[..baseLength].TrimEnd('-')}{suffixText}";
    }

    await using var transaction =
        await _dbContext.Database.BeginTransactionAsync(cancellationToken);

    var user = new User
    {
        Id = Guid.NewGuid(),
        FullName = fullName,
        Email = email,
        EmailVerified = false,
        IsActive = true,
        CreatedAtUtc = DateTime.UtcNow
    };

    user.PasswordHash = _passwordService.HashPassword(user, request.Password);

    _dbContext.Users.Add(user);

    var organization = new Organization
    {
        Id = Guid.NewGuid(),
        Name = organizationName,
        Slug = slug,
        OwnerUserId = user.Id,
        CreatedAtUtc = DateTime.UtcNow,
        IsActive = true
    };

    _dbContext.Organizations.Add(organization);

    _dbContext.OrganizationMemberships.Add(new OrganizationMembership
    {
        Id = Guid.NewGuid(),
        UserId = user.Id,
        OrganizationId = organization.Id,
        Role = "Owner",
        IsActive = true,
        CreatedAtUtc = DateTime.UtcNow
    });

    await _dbContext.SaveChangesAsync(cancellationToken);
    await transaction.CommitAsync(cancellationToken);

    try
    {
        await _emailVerificationService.CreateVerificationTokenAsync(user);
    }
    catch (Exception)
    {
        // The account is created. The user can request verification again.
        // Do not return the verification token to the client.
    }

    return StatusCode(StatusCodes.Status201Created, new
    {
        message = "Account created. Please check your email to verify it before signing in."
    });
}

    [HttpPost("complete-external-registration")]
    [Authorize]
    public async Task<IActionResult> CompleteExternalRegistration(
        [FromBody] CompleteExternalRegistrationRequest request,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(IdentityRoles.GetUserId(User), out var userId))
            return Unauthorized();

        var organizationName = request.OrganizationName?.Trim();
        if (string.IsNullOrWhiteSpace(organizationName) || organizationName.Length > 200)
            return BadRequest(new { message = "Enter an organization name up to 200 characters." });

        var user = await _dbContext.Users.SingleOrDefaultAsync(
            candidate => candidate.Id == userId && candidate.IsActive && candidate.EmailVerified,
            cancellationToken);
        if (user is null)
            return Unauthorized();

        if (await _dbContext.OrganizationMemberships.AnyAsync(
                membership => membership.UserId == userId && membership.IsActive,
                cancellationToken))
            return Conflict(new { message = "This account already belongs to an organization." });

        var slugBase = System.Text.RegularExpressions.Regex
            .Replace(organizationName.ToLowerInvariant(), @"[^a-z0-9]+", "-")
            .Trim('-');
        if (string.IsNullOrWhiteSpace(slugBase))
            return BadRequest(new { message = "Choose a name containing letters or numbers." });
        if (slugBase.Length > 80) slugBase = slugBase[..80].TrimEnd('-');

        await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);
        var slug = slugBase;
        for (var suffix = 2; await _dbContext.Organizations.AnyAsync(
                   organization => organization.Slug == slug, cancellationToken); suffix++)
        {
            var suffixText = $"-{suffix}";
            slug = $"{slugBase[..Math.Min(slugBase.Length, 100 - suffixText.Length)].TrimEnd('-')}{suffixText}";
        }

        var organization = new MarketPulse.Api.Modules.Tenancy.Organization
        {
            Id = Guid.NewGuid(),
            Name = organizationName,
            Slug = slug,
            OwnerUserId = userId,
            CreatedAtUtc = DateTime.UtcNow,
            IsActive = true
        };
        _dbContext.Organizations.Add(organization);
        _dbContext.OrganizationMemberships.Add(new OrganizationMembership
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            OrganizationId = organization.Id,
            Role = IdentityRoles.Owner,
            IsActive = true,
            CreatedAtUtc = DateTime.UtcNow
        });
        await _dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Ok(new { message = "Organization created. Your workspace is ready." });
    }

    private bool HasTrustedOrigin()
{
    var origin = Request.Headers.Origin.ToString();

    var configuredOrigins = _configuration.GetSection("Client:AllowedOrigins").Get<string[]>()
        ?? ["https://localhost:7198"];
    return configuredOrigins.Any(allowed =>
        string.Equals(origin, allowed, StringComparison.OrdinalIgnoreCase));
}

    private Task<List<OrganizationMembership>> GetActiveMembershipsAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        return _dbContext.OrganizationMemberships
            .Include(membership => membership.Organization)
            .Where(membership => membership.UserId == userId &&
                                 membership.IsActive &&
                                 membership.Organization.IsActive)
            .OrderBy(membership => membership.Organization.Name)
            .ToListAsync(cancellationToken);
    }

    private static object CreateSessionResponse(
        string accessToken,
        IReadOnlyCollection<OrganizationMembership> memberships)
    {
        return new
        {
            accessToken,
            tokenType = "Bearer",
            expiresIn = 900,
            organizations = memberships.Select(membership => new
            {
                id = membership.OrganizationId,
                name = membership.Organization.Name,
                slug = membership.Organization.Slug,
                role = membership.Role
            })
        };
    }


}

public sealed record LoginRequest(string Email, string Password, bool RememberMe = false);
public sealed record RegisterRequest(
    string FullName,
    string Email,
    string OrganizationName,
    string Password);
public sealed record CompleteExternalRegistrationRequest(string OrganizationName);
