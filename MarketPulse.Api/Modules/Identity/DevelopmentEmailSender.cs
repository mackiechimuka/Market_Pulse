
namespace MarketPulse.Api.Modules.Identity;

public class DevelopmentEmailSender : IEmailSender
{
    private readonly ILogger<DevelopmentEmailSender> _logger;

    public DevelopmentEmailSender(
        ILogger<DevelopmentEmailSender> logger)
    {
        _logger = logger;
    }

    public Task SendVerificationEmailAsync(
        string email,
        string verificationUrl)
    {
        _logger.LogInformation(
            "Development email verification link generated for {Email}. Link: {VerificationUrl}",
            email,
            verificationUrl);

        return Task.CompletedTask;
    }

    public Task SendOrganizationInvitationAsync(
        string email,
        string organizationName,
        string invitationUrl)
    {
        _logger.LogInformation(
            "Development organization invitation generated for {Email} to {Organization}. Token: {Token}",
            email,
            organizationName,
            invitationUrl);
        return Task.CompletedTask;
    }

    public Task SendPasswordRecoveryAsync(string email, string recoveryUrl)
    {
        _logger.LogInformation(
            "Development password recovery link generated for {Email}. Link: {RecoveryUrl}",
            email,
            recoveryUrl);
        return Task.CompletedTask;
    }
}
