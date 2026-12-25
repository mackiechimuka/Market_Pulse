using System.Security.Claims;

namespace MarketPulse.Api.Modules.Identity;

public static class IdentityRoles
{
    public const string Owner = "Owner";
    public const string Admin = "Admin";
    public const string Member = "Member";
    public const string TenantIdClaim = "marketpulse:tenant_id";
    public const string TenantRoleClaim = "marketpulse:tenant_role";
    public const string MembershipClaim = "marketpulse:membership";

    public static bool IsAdministrator(string? role) =>
        string.Equals(role, Owner, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(role, Admin, StringComparison.OrdinalIgnoreCase);

    public static string? GetUserId(ClaimsPrincipal principal) =>
        principal.FindFirstValue(ClaimTypes.NameIdentifier) ??
        principal.FindFirstValue("sub");
}
