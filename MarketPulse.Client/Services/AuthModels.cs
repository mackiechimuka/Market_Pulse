namespace MarketPulse.Client.Services;

public sealed record LoginRequest(
    string Email,
    string Password,
    bool RememberMe = false);

public sealed record RegistrationRequest(
    string FullName,
    string Email,
    string OrganizationName,
    string Password);

public sealed record VerificationRequest(string Token);

public sealed record EmailVerificationRequest(string Email);

public sealed record AuthResponse(
    string AccessToken,
    string TokenType,
    int ExpiresIn,
    IReadOnlyList<OrganizationSession> Organizations);

public sealed record OrganizationSession(Guid Id, string Name, string Slug, string Role);
public sealed record ExternalProvidersResponse(bool Google, bool Microsoft);
public sealed record OrganizationRegistrationRequest(string OrganizationName);
public sealed record PasswordRecoveryConfirmation(string Token, string Password);
public sealed record InvitationAcceptanceRequest(string Token, string? FullName, string? Password);
public sealed record InvitationAcceptanceResponse(
    string? Message,
    string? AccessToken,
    string? TokenType,
    int? ExpiresIn,
    IReadOnlyList<OrganizationSession>? Organizations);
public sealed record CreateInvitationClientRequest(string Email, string Role);
public sealed record InvitationSummary(Guid Id, string Email, string Role, DateTime CreatedAtUtc, DateTime ExpiresAtUtc);

public sealed record ApiMessageResponse(string Message);

public sealed record ApiOperationResult(bool Success, string Message);
