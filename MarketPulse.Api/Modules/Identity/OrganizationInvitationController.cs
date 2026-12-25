using System.Security.Claims;
using MarketPulse.Api.Modules.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace MarketPulse.Api.Modules.Identity;

[ApiController]
[EnableRateLimiting("identity")]
[Route("api/identity/invitations")]
public sealed class OrganizationInvitationController : ControllerBase
{
    private static readonly TimeSpan InvitationLifetime = TimeSpan.FromDays(7);
    private readonly MarketPulseDbContext _dbContext;
    private readonly ITenantContext _tenantContext;
    private readonly IEmailSender _emailSender;
    private readonly IPasswordService _passwordService;
    private readonly IAccessTokenService _accessTokenService;
    private readonly IRefreshTokenService _refreshTokenService;
    private readonly IConfiguration _configuration;

    public OrganizationInvitationController(
        MarketPulseDbContext dbContext,
        ITenantContext tenantContext,
        IEmailSender emailSender,
        IPasswordService passwordService,
        IAccessTokenService accessTokenService,
        IRefreshTokenService refreshTokenService,
        IConfiguration configuration)
    {
        _dbContext = dbContext;
        _tenantContext = tenantContext;
        _emailSender = emailSender;
        _passwordService = passwordService;
        _accessTokenService = accessTokenService;
        _refreshTokenService = refreshTokenService;
        _configuration = configuration;
    }

    [HttpGet]
    [Authorize(Policy = "TenantAdmin")]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        if (_tenantContext.OrganizationId is not Guid organizationId)
            return BadRequest(new { message = "Choose an organization before managing invitations." });

        var now = DateTime.UtcNow;
        var invitations = await _dbContext.Invitations
            .AsNoTracking()
            .Where(invitation => invitation.OrganizationId == organizationId &&
                                 invitation.AcceptedAtUtc == null &&
                                 invitation.RevokedAtUtc == null &&
                                 invitation.ExpiresAtUtc > now)
            .OrderByDescending(invitation => invitation.CreatedAtUtc)
            .Select(invitation => new
            {
                invitation.Id,
                invitation.Email,
                invitation.Role,
                invitation.CreatedAtUtc,
                invitation.ExpiresAtUtc
            })
            .ToListAsync(cancellationToken);

        return Ok(invitations);
    }

    [HttpPost]
    [Authorize(Policy = "TenantAdmin")]
    public async Task<IActionResult> Create(
        [FromBody] CreateInvitationRequest request,
        CancellationToken cancellationToken)
    {
        if (_tenantContext.OrganizationId is not Guid organizationId)
            return BadRequest(new { message = "Choose an organization before inviting a teammate." });

        var email = IdentitySecurity.NormalizeEmail(request.Email ?? string.Empty);
        var role = request.Role?.Trim();
        if (!System.Net.Mail.MailAddress.TryCreate(email, out var address) ||
            !string.Equals(address.Address, email, StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new { message = "Enter a valid email address." });
        }

        if (!string.Equals(role, IdentityRoles.Admin, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(role, IdentityRoles.Member, StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new { message = "Invitations can grant Admin or Member access only." });
        }

        var organization = await _dbContext.Organizations
            .SingleOrDefaultAsync(item => item.Id == organizationId && item.IsActive, cancellationToken);
        if (organization is null)
            return NotFound(new { message = "The selected organization is unavailable." });

        var existingUser = await _dbContext.Users
            .SingleOrDefaultAsync(user => user.Email == email && user.IsActive, cancellationToken);
        if (existingUser is not null && await _dbContext.OrganizationMemberships.AnyAsync(
                membership => membership.UserId == existingUser.Id &&
                              membership.OrganizationId == organizationId &&
                              membership.IsActive,
                cancellationToken))
        {
            return Conflict(new { message = "This person is already a member of the organization." });
        }

        var now = DateTime.UtcNow;
        var hasPendingInvite = await _dbContext.Invitations.AnyAsync(invitation =>
            invitation.OrganizationId == organizationId && invitation.Email == email &&
            invitation.AcceptedAtUtc == null && invitation.RevokedAtUtc == null &&
            invitation.ExpiresAtUtc > now, cancellationToken);
        if (hasPendingInvite)
            return Conflict(new { message = "An active invitation already exists for this email." });

        var rawToken = IdentitySecurity.CreateOpaqueToken();
        var invitation = new Invitation
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            Email = email,
            Role = string.Equals(role, IdentityRoles.Admin, StringComparison.OrdinalIgnoreCase)
                ? IdentityRoles.Admin
                : IdentityRoles.Member,
            TokenHash = IdentitySecurity.HashToken(rawToken),
            CreatedAtUtc = now,
            ExpiresAtUtc = now.Add(InvitationLifetime)
        };

        _dbContext.Invitations.Add(invitation);
        await _dbContext.SaveChangesAsync(cancellationToken);
        var invitationUrl = IdentitySecurity.ClientLink(
            _configuration, $"/accept-invitation?token={Uri.EscapeDataString(rawToken)}");
        try
        {
            await _emailSender.SendOrganizationInvitationAsync(email, organization.Name, invitationUrl);
        }
        catch (Exception exception)
        {
            invitation.RevokedAtUtc = DateTime.UtcNow;
            await _dbContext.SaveChangesAsync(cancellationToken);
            HttpContext.RequestServices.GetRequiredService<ILogger<OrganizationInvitationController>>()
                .LogError(exception, "Could not send an organization invitation.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { message = "The invitation could not be delivered. Please try again." });
        }

        return Ok(new
        {
            message = "Invitation sent.",
            expiresAtUtc = invitation.ExpiresAtUtc
        });
    }

    [HttpDelete("{invitationId:guid}")]
    [Authorize(Policy = "TenantAdmin")]
    public async Task<IActionResult> Revoke(Guid invitationId, CancellationToken cancellationToken)
    {
        if (_tenantContext.OrganizationId is not Guid organizationId)
            return BadRequest(new { message = "Choose an organization before managing invitations." });

        var invitation = await _dbContext.Invitations.SingleOrDefaultAsync(item =>
            item.Id == invitationId && item.OrganizationId == organizationId &&
            item.AcceptedAtUtc == null && item.RevokedAtUtc == null,
            cancellationToken);
        if (invitation is null)
            return NotFound();

        invitation.RevokedAtUtc = DateTime.UtcNow;
        await _dbContext.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    [HttpPost("accept")]
    [AllowAnonymous]
    public async Task<IActionResult> Accept(
        [FromBody] AcceptInvitationRequest request,
        CancellationToken cancellationToken)
    {
        var rawToken = request.Token?.Trim();
        if (string.IsNullOrWhiteSpace(rawToken))
            return BadRequest(new { message = "An invitation token is required." });

        var tokenHash = IdentitySecurity.HashToken(rawToken);
        await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);
        var now = DateTime.UtcNow;
        var invitation = await _dbContext.Invitations
            .Include(item => item.Organization)
            .SingleOrDefaultAsync(item => item.TokenHash == tokenHash, cancellationToken);
        if (invitation is null || invitation.AcceptedAtUtc.HasValue ||
            invitation.RevokedAtUtc.HasValue || invitation.ExpiresAtUtc <= now ||
            !invitation.Organization.IsActive)
        {
            return BadRequest(new { message = "This invitation is invalid or expired. Ask an organization administrator for a new invitation." });
        }

        var userIdText = IdentityRoles.GetUserId(User);
        Guid? authenticatedUserId = Guid.TryParse(userIdText, out var parsedUserId) ? parsedUserId : null;
        var user = await _dbContext.Users.SingleOrDefaultAsync(
            candidate => candidate.Email == invitation.Email,
            cancellationToken);

        if (user is not null && (!authenticatedUserId.HasValue || user.Id != authenticatedUserId.Value))
        {
            return Conflict(new { message = "Sign in to the existing account for this email, then accept the invitation." });
        }

        var createdAccount = false;
        if (user is null)
        {
            var fullName = request.FullName?.Trim();
            if (string.IsNullOrWhiteSpace(fullName) || fullName.Length > 200 ||
                string.IsNullOrWhiteSpace(request.Password) || request.Password.Length < 8)
            {
                return BadRequest(new { message = "Enter your name and choose a password with at least 8 characters." });
            }

            user = new User
            {
                Id = Guid.NewGuid(),
                FullName = fullName,
                Email = invitation.Email,
                EmailVerified = true,
                IsActive = true,
                CreatedAtUtc = now
            };
            user.PasswordHash = _passwordService.HashPassword(user, request.Password);
            _dbContext.Users.Add(user);
            createdAccount = true;
        }
        else if (!user.IsActive)
        {
            return Conflict(new { message = "This account cannot accept invitations. Contact support." });
        }

        var membership = await _dbContext.OrganizationMemberships.SingleOrDefaultAsync(item =>
            item.UserId == user.Id && item.OrganizationId == invitation.OrganizationId,
            cancellationToken);
        if (membership is null)
        {
            membership = new OrganizationMembership
            {
                Id = Guid.NewGuid(),
                UserId = user.Id,
                OrganizationId = invitation.OrganizationId,
                Role = invitation.Role,
                IsActive = true,
                CreatedAtUtc = now
            };
            _dbContext.OrganizationMemberships.Add(membership);
        }
        else if (!membership.IsActive)
        {
            membership.IsActive = true;
            membership.Role = invitation.Role;
        }

        var claimed = await _dbContext.Invitations
            .Where(item => item.Id == invitation.Id &&
                           item.AcceptedAtUtc == null &&
                           item.RevokedAtUtc == null &&
                           item.ExpiresAtUtc > now)
            .ExecuteUpdateAsync(setters => setters.SetProperty(
                item => item.AcceptedAtUtc, now), cancellationToken);
        if (claimed != 1)
            return BadRequest(new { message = "This invitation has already been used or expired." });
        invitation.AcceptedAtUtc = now;
        await _dbContext.SaveChangesAsync(cancellationToken);

        object response = new { message = "Invitation accepted. You can now access the organization." };
        if (createdAccount && user is not null)
        {
            var memberships = await _dbContext.OrganizationMemberships
                .Include(item => item.Organization)
                .Where(item => item.UserId == user.Id && item.IsActive && item.Organization.IsActive)
                .ToListAsync(cancellationToken);
            var accessToken = _accessTokenService.CreateAccessToken(user, memberships);
            var refreshToken = await _refreshTokenService.CreateAsync(user.Id, cancellationToken: cancellationToken);
            Response.Cookies.Append("marketpulse_refresh", refreshToken, AuthCookieOptions.Refresh());
            response = new
            {
                accessToken,
                tokenType = "Bearer",
                expiresIn = 900,
                organizations = memberships.Select(item => new
                {
                    id = item.OrganizationId,
                    name = item.Organization.Name,
                    slug = item.Organization.Slug,
                    role = item.Role
                })
            };
        }

        await transaction.CommitAsync(cancellationToken);
        return Ok(response);
    }
}

public sealed record CreateInvitationRequest(string Email, string Role);
public sealed record AcceptInvitationRequest(string Token, string? FullName, string? Password);
