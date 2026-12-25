
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using MarketPulse.Api.Modules.Tenancy;

namespace MarketPulse.Api.Modules.Identity;

public class RefreshTokenService : IRefreshTokenService
{
    private readonly MarketPulseDbContext _dbContext;

    private static readonly TimeSpan TokenLifetime =
        TimeSpan.FromDays(30);

    public RefreshTokenService(MarketPulseDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<string> CreateAsync(
        Guid userId,
        bool persistent = false,
        CancellationToken cancellationToken = default)
    {
        var userExists = await _dbContext.Users
            .AnyAsync(
                user => user.Id == userId && user.IsActive,
                cancellationToken);

        if (!userExists)
        {
            throw new InvalidOperationException(
                "Cannot create a refresh token for an inactive or missing user.");
        }

        var rawToken = Convert.ToBase64String(
            RandomNumberGenerator.GetBytes(64));

        var now = DateTime.UtcNow;

        var refreshToken = new RefreshToken
        {
            UserId = userId,
            TokenHash = HashToken(rawToken),
            CreatedAtUtc = now,
            ExpiresAtUtc = now.Add(TokenLifetime),
            IsPersistent = persistent
        };

        _dbContext.RefreshTokens.Add(refreshToken);

        await _dbContext.SaveChangesAsync(cancellationToken);

        return rawToken;
    }

    public async Task<(Guid UserId, string NewToken, bool IsPersistent)?> RotateAsync(
        string currentToken,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(currentToken))
        {
            return null;
        }

        var tokenHash = HashToken(currentToken);
        var now = DateTime.UtcNow;

        await using var transaction =
            await _dbContext.Database.BeginTransactionAsync(
                cancellationToken);

        var storedToken = await _dbContext.RefreshTokens
            .Include(token => token.User)
            .SingleOrDefaultAsync(
                token => token.TokenHash == tokenHash,
                cancellationToken);

        if (storedToken is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return null;
        }

        if (storedToken.RevokedAtUtc.HasValue)
        {
            // A revoked token was presented again. Revoke any remaining
            // active refresh tokens belonging to this user.
            var activeTokens = await _dbContext.RefreshTokens
                .Where(token =>
                    token.UserId == storedToken.UserId &&
                    token.RevokedAtUtc == null)
                .ToListAsync(cancellationToken);

            foreach (var token in activeTokens)
            {
                token.RevokedAtUtc = now;
            }

            await _dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return null;
        }

        if (storedToken.ExpiresAtUtc <= now ||
            !storedToken.User.IsActive)
        {
            storedToken.RevokedAtUtc = now;

            await _dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return null;
        }

        var rawNewToken = Convert.ToBase64String(
            RandomNumberGenerator.GetBytes(64));

        var replacement = new RefreshToken
        {
            UserId = storedToken.UserId,
            TokenHash = HashToken(rawNewToken),
            CreatedAtUtc = now,
            ExpiresAtUtc = now.Add(TokenLifetime),
            IsPersistent = storedToken.IsPersistent
        };

        storedToken.RevokedAtUtc = now;
        storedToken.ReplacedByTokenId = replacement.Id;

        _dbContext.RefreshTokens.Add(replacement);

        await _dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return (storedToken.UserId, rawNewToken, storedToken.IsPersistent);
    }

    public async Task RevokeAsync(
        string currentToken,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(currentToken))
        {
            return;
        }

        var tokenHash = HashToken(currentToken);

        var storedToken = await _dbContext.RefreshTokens
            .SingleOrDefaultAsync(
                token => token.TokenHash == tokenHash,
                cancellationToken);

        if (storedToken is null || storedToken.RevokedAtUtc.HasValue)
        {
            return;
        }

        storedToken.RevokedAtUtc = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task RevokeAllForUserAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var activeTokens = await _dbContext.RefreshTokens
            .Where(token => token.UserId == userId &&
                            token.RevokedAtUtc == null &&
                            token.ExpiresAtUtc > now)
            .ToListAsync(cancellationToken);

        foreach (var token in activeTokens)
            token.RevokedAtUtc = now;

        if (activeTokens.Count > 0)
            await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private static string HashToken(string token)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return Convert.ToHexString(bytes);
    }
}
