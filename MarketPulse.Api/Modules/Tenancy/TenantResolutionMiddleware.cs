using System.Security.Claims;
using MarketPulse.Api.Modules.Identity;
using Microsoft.EntityFrameworkCore;

namespace MarketPulse.Api.Modules.Tenancy;

public sealed class TenantResolutionMiddleware
{
    private const string TenantHeader = "X-MarketPulse-Tenant";
    private readonly RequestDelegate _next;

    public TenantResolutionMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(
        HttpContext httpContext,
        MarketPulseDbContext dbContext,
        TenantContext tenantContext)
    {
        var slug = ResolveTenantSlug(httpContext);
        Guid? authenticatedUserId = Guid.TryParse(
            IdentityRoles.GetUserId(httpContext.User), out var userId)
            ? userId
            : null;

        if (string.IsNullOrWhiteSpace(slug) && authenticatedUserId.HasValue)
        {
            var memberships = await dbContext.OrganizationMemberships
                .AsNoTracking()
                .Include(membership => membership.Organization)
                .Where(membership => membership.UserId == authenticatedUserId.Value &&
                                     membership.IsActive &&
                                     membership.Organization.IsActive)
                .OrderBy(membership => membership.Organization.Name)
                .Take(2)
                .ToListAsync(httpContext.RequestAborted);

            if (memberships.Count == 1)
                slug = memberships[0].Organization.Slug;
        }

        if (string.IsNullOrWhiteSpace(slug))
        {
            await _next(httpContext);
            return;
        }

        slug = slug.Trim().ToLowerInvariant();
        var organization = await dbContext.Organizations
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Slug == slug && item.IsActive,
                httpContext.RequestAborted);

        if (organization is null)
        {
            httpContext.Response.StatusCode = StatusCodes.Status404NotFound;
            await httpContext.Response.WriteAsJsonAsync(
                new { message = "The selected organization was not found." },
                httpContext.RequestAborted);
            return;
        }

        tenantContext.SetTenant(organization.Id, organization.Slug);

        if (authenticatedUserId.HasValue)
        {
            var membership = await dbContext.OrganizationMemberships
                .AsNoTracking()
                .Include(item => item.User)
                .SingleOrDefaultAsync(item =>
                        item.UserId == authenticatedUserId.Value &&
                        item.OrganizationId == organization.Id &&
                        item.IsActive,
                    httpContext.RequestAborted);

            if (membership is null || !membership.User.IsActive || !membership.User.EmailVerified)
            {
                httpContext.Response.StatusCode = StatusCodes.Status403Forbidden;
                await httpContext.Response.WriteAsJsonAsync(
                    new { message = "You do not have access to this organization." },
                    httpContext.RequestAborted);
                return;
            }

            if (httpContext.User.Identity is ClaimsIdentity identity)
            {
                RemoveTenantClaims(identity);
                identity.AddClaim(new Claim(IdentityRoles.TenantIdClaim, organization.Id.ToString("N")));
                identity.AddClaim(new Claim(IdentityRoles.TenantRoleClaim, membership.Role));
                identity.AddClaim(new Claim(ClaimTypes.Role, membership.Role));
            }
        }

        await _next(httpContext);
    }

    private static string? ResolveTenantSlug(HttpContext context)
    {
        if (context.Request.Headers.TryGetValue(TenantHeader, out var requestedTenant) &&
            !string.IsNullOrWhiteSpace(requestedTenant))
        {
            return requestedTenant.ToString();
        }

        var parts = context.Request.Host.Host.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3 || string.Equals(parts[0], "www", StringComparison.OrdinalIgnoreCase))
            return null;

        return parts[0];
    }

    private static void RemoveTenantClaims(ClaimsIdentity identity)
    {
        foreach (var claim in identity.Claims.Where(claim =>
                     claim.Type == IdentityRoles.TenantIdClaim ||
                     claim.Type == IdentityRoles.TenantRoleClaim ||
                     claim.Type == ClaimTypes.Role).ToList())
        {
            identity.RemoveClaim(claim);
        }
    }
}
