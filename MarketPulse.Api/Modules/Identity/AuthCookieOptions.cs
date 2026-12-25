namespace MarketPulse.Api.Modules.Identity;

public static class AuthCookieOptions
{
    public static CookieOptions Refresh(bool persistent = false)
    {
        return new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Path = "/api/identity/auth",
            Expires = persistent ? DateTimeOffset.UtcNow.AddDays(30) : null,
            IsEssential = true
        };
    }
}
