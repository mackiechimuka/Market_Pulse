
namespace MarketPulse.Api.Modules.Identity;

public interface IEmailSender
{
    Task SendVerificationEmailAsync(
        string email,
        string verificationUrl);

    Task SendOrganizationInvitationAsync(
        string email,
        string organizationName,
        string invitationUrl);

    Task SendPasswordRecoveryAsync(
        string email,
        string recoveryUrl);
}
