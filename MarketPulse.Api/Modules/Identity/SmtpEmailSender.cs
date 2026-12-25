using System.Net;
using System.Net.Mail;
using System.Text;

namespace MarketPulse.Api.Modules.Identity;

public sealed class SmtpEmailSender : IEmailSender
{
    private readonly IConfiguration _configuration;
    private readonly ILogger<SmtpEmailSender> _logger;

    public SmtpEmailSender(IConfiguration configuration, ILogger<SmtpEmailSender> logger)
    {
        _configuration = configuration;
        _logger = logger;
    }

    public Task SendVerificationEmailAsync(string email, string verificationUrl) =>
        SendAsync(email, "Verify your MarketPulse email",
            $"Use this secure link to verify your email address:\n\n{verificationUrl}\n\nIf you did not create this account, ignore this message.");

    public Task SendOrganizationInvitationAsync(string email, string organizationName, string invitationUrl) =>
        SendAsync(email, $"Invitation to join {organizationName}",
            $"You have been invited to join {organizationName} on MarketPulse.\n\nAccept the invitation:\n{invitationUrl}\n\nThis invitation expires in seven days. If you were not expecting it, ignore this message.");

    public Task SendPasswordRecoveryAsync(string email, string recoveryUrl) =>
        SendAsync(email, "Reset your MarketPulse password",
            $"Use this secure link to choose a new password:\n\n{recoveryUrl}\n\nThe link expires in one hour. If you did not request this, ignore this message.");

    private async Task SendAsync(string recipient, string subject, string body)
    {
        var host = _configuration["Smtp:Host"];
        var from = _configuration["Smtp:FromAddress"];
        var port = _configuration.GetValue("Smtp:Port", 587);
        if (string.IsNullOrWhiteSpace(host) || !int.TryParse(port.ToString(), out var validPort) ||
            validPort is < 1 or > 65535 || string.IsNullOrWhiteSpace(from) ||
            !MailAddress.TryCreate(from, out var sender))
            throw new InvalidOperationException("SMTP host, valid port, and from address are required.");

        if (!_configuration.GetValue("Smtp:UseTls", false))
            throw new InvalidOperationException("SMTP TLS must be enabled.");
        if (!MailAddress.TryCreate(recipient, out var destination))
            throw new InvalidOperationException("The email recipient is invalid.");

        using var message = new MailMessage(sender, destination)
        {
            Subject = subject,
            Body = body,
            BodyEncoding = Encoding.UTF8,
            SubjectEncoding = Encoding.UTF8,
            IsBodyHtml = false
        };
        using var client = new SmtpClient(host, validPort)
        {
            EnableSsl = true,
            UseDefaultCredentials = false,
            Timeout = 15000
        };
        var username = _configuration["Smtp:Username"];
        var password = _configuration["Smtp:Password"];
        if (!string.IsNullOrWhiteSpace(username))
        {
            if (string.IsNullOrWhiteSpace(password))
                throw new InvalidOperationException("SMTP password is required when a username is configured.");
            client.Credentials = new NetworkCredential(username, password);
        }

        try { await client.SendMailAsync(message); }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Could not send an identity email.");
            throw;
        }
    }
}
