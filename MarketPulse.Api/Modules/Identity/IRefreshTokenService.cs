namespace MarketPulse.Api.Modules.Identity;

public interface IRefreshTokenService
{
    Task<string> CreateAsync(
        Guid userId,
        bool persistent = false,
        CancellationToken cancellationToken = default);

    Task<(Guid UserId, string NewToken, bool IsPersistent)?> RotateAsync(
        string currentToken,
        CancellationToken cancellationToken = default);

    Task RevokeAsync(
        string currentToken,
        CancellationToken cancellationToken = default);

    Task RevokeAllForUserAsync(
        Guid userId,
        CancellationToken cancellationToken = default);
}
