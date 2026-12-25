using MarketPulse.Api.Modules.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace MarketPulse.Api.Modules.Identity;

[ApiController]
[EnableRateLimiting("identity")]
[AllowAnonymous]
[Route("api/identity/password-recovery")]
public sealed class PasswordRecoveryController : ControllerBase
{
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(1);
    private readonly MarketPulseDbContext _dbContext;
    private readonly IPasswordService _passwordService;
    private readonly IEmailSender _emailSender;
    private readonly IRefreshTokenService _refreshTokenService;
    private readonly IConfiguration _configuration;

    public PasswordRecoveryController(
        MarketPulseDbContext dbContext,
        IPasswordService passwordService,
        IEmailSender emailSender,
        IRefreshTokenService refreshTokenService,
        IConfiguration configuration)
    {
        _dbContext = dbContext;
        _passwordService = passwordService;
        _emailSender = emailSender;
        _refreshTokenService = refreshTokenService;
        _configuration = configuration;
    }

    [HttpPost("request")]
    public async Task<IActionResult> StartRecovery(
        [FromBody] PasswordRecoveryRequest request,
        CancellationToken cancellationToken)
    {
        var normalizedEmail = IdentitySecurity.NormalizeEmail(request.Email ?? string.Empty);
        var user = await _dbContext.Users.SingleOrDefaultAsync(
            candidate => candidate.Email == normalizedEmail &&
                         candidate.IsActive && candidate.EmailVerified,
            cancellationToken);

        if (user is not null)
        {
            var now = DateTime.UtcNow;
            var oldTokens = await _dbContext.PasswordResetTokens
                .Where(token => token.UserId == user.Id && token.UsedAtUtc == null)
                .ToListAsync(cancellationToken);
            foreach (var oldToken in oldTokens)
                oldToken.UsedAtUtc = now;

            var rawToken = IdentitySecurity.CreateOpaqueToken();
            _dbContext.PasswordResetTokens.Add(new PasswordResetToken
            {
                Id = Guid.NewGuid(),
                UserId = user.Id,
                TokenHash = IdentitySecurity.HashToken(rawToken),
                CreatedAtUtc = now,
                ExpiresAtUtc = now.Add(TokenLifetime)
            });
            await _dbContext.SaveChangesAsync(cancellationToken);

            try
            {
                var recoveryUrl = IdentitySecurity.ClientLink(
                    _configuration, $"/reset-password?token={Uri.EscapeDataString(rawToken)}");
                await _emailSender.SendPasswordRecoveryAsync(user.Email, recoveryUrl);
            }
            catch (Exception exception)
            {
                HttpContext.RequestServices.GetRequiredService<ILogger<PasswordRecoveryController>>()
                    .LogError(exception, "Could not send a password recovery message.");
            }
        }

        return Ok(new
        {
            message = "If an eligible account exists, password recovery instructions will be sent."
        });
    }

    [HttpPost("confirm")]
    public async Task<IActionResult> Confirm(
        [FromBody] ConfirmPasswordRecoveryRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Token) ||
            string.IsNullOrWhiteSpace(request.Password) ||
            request.Password.Length < 8)
        {
            return BadRequest(new { message = "Use a valid recovery link and a password of at least 8 characters." });
        }

        var tokenHash = IdentitySecurity.HashToken(request.Token.Trim());
        await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);
        var token = await _dbContext.PasswordResetTokens
            .Include(candidate => candidate.User)
            .SingleOrDefaultAsync(candidate => candidate.TokenHash == tokenHash, cancellationToken);
        var now = DateTime.UtcNow;

        if (token is null || token.UsedAtUtc.HasValue || token.ExpiresAtUtc <= now ||
            !token.User.IsActive || !token.User.EmailVerified)
        {
            return BadRequest(new { message = "This recovery link is invalid or expired. Request a new one." });
        }

        var claimed = await _dbContext.PasswordResetTokens
            .Where(candidate => candidate.Id == token.Id &&
                                candidate.UsedAtUtc == null &&
                                candidate.ExpiresAtUtc > now)
            .ExecuteUpdateAsync(setters => setters.SetProperty(
                candidate => candidate.UsedAtUtc, now), cancellationToken);
        if (claimed != 1)
            return BadRequest(new { message = "This recovery link is invalid or expired. Request a new one." });

        token.User.PasswordHash = _passwordService.HashPassword(token.User, request.Password);
        token.UsedAtUtc = now;
        await _dbContext.PasswordResetTokens
            .Where(candidate => candidate.UserId == token.UserId &&
                                candidate.Id != token.Id && candidate.UsedAtUtc == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(
                candidate => candidate.UsedAtUtc, now), cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
        await _refreshTokenService.RevokeAllForUserAsync(token.UserId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Ok(new { message = "Your password has been updated. Sign in with your new password." });
    }
}

public sealed record PasswordRecoveryRequest(string Email);
public sealed record ConfirmPasswordRecoveryRequest(string Token, string Password);
