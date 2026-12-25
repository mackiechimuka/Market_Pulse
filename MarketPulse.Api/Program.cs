using System.Security.Claims;
using MarketPulse.Api.Modules.Identity;
using MarketPulse.Api.Modules.Tenancy;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers();

var signingKey = builder.Configuration["Jwt:SigningKey"]
    ?? throw new InvalidOperationException("JWT signing key is not configured.");

var authentication = builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.MapInboundClaims = false;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidIssuer = "MarketPulse.Api",
        ValidateAudience = true,
        ValidAudience = "MarketPulse.Client",
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Convert.FromBase64String(signingKey)),
        ValidateLifetime = true,
        ClockSkew = TimeSpan.FromSeconds(30),
        NameClaimType = "email",
        RoleClaimType = ClaimTypes.Role
    };
})
.AddCookie("MarketPulse.External", options =>
{
    options.Cookie.Name = "__Host-MarketPulse.External";
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.Path = "/";
    options.ExpireTimeSpan = TimeSpan.FromMinutes(5);
    options.SlidingExpiration = false;
});

var googleId = builder.Configuration["Authentication:Google:ClientId"];
var googleSecret = builder.Configuration["Authentication:Google:ClientSecret"];
if (!string.IsNullOrWhiteSpace(googleId) && !string.IsNullOrWhiteSpace(googleSecret))
{
    authentication.AddOpenIdConnect("Google", options => ConfigureOpenIdConnect(
        options, "https://accounts.google.com", googleId, googleSecret, "/signin-google", builder.Configuration));
}

var microsoftId = builder.Configuration["Authentication:Microsoft:ClientId"];
var microsoftSecret = builder.Configuration["Authentication:Microsoft:ClientSecret"];
var microsoftTenant = builder.Configuration["Authentication:Microsoft:TenantId"];
if (!string.IsNullOrWhiteSpace(microsoftId) &&
    !string.IsNullOrWhiteSpace(microsoftSecret) &&
    !string.IsNullOrWhiteSpace(microsoftTenant))
{
    authentication.AddOpenIdConnect("Microsoft", options => ConfigureOpenIdConnect(
        options,
        $"https://login.microsoftonline.com/{microsoftTenant}/v2.0",
        microsoftId,
        microsoftSecret,
        "/signin-microsoft",
        builder.Configuration));
}

builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
    options.AddPolicy("TenantMember", policy => policy
        .RequireAuthenticatedUser()
        .RequireClaim(IdentityRoles.TenantIdClaim));
    options.AddPolicy("TenantAdmin", policy => policy
        .RequireAuthenticatedUser()
        .RequireClaim(IdentityRoles.TenantIdClaim)
        .RequireRole(IdentityRoles.Owner, IdentityRoles.Admin));
    options.AddPolicy("TenantOwner", policy => policy
        .RequireAuthenticatedUser()
        .RequireClaim(IdentityRoles.TenantIdClaim)
        .RequireRole(IdentityRoles.Owner));
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("identity", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});

var clientOrigins = builder.Configuration.GetSection("Client:AllowedOrigins").Get<string[]>()
    ?? ["https://localhost:7198"];
if (clientOrigins.Length == 0 || clientOrigins.Any(origin =>
        !Uri.TryCreate(origin, UriKind.Absolute, out var parsed) ||
        parsed.Scheme != Uri.UriSchemeHttps))
    throw new InvalidOperationException("Client:AllowedOrigins must contain HTTPS origins only.");
builder.Services.AddCors(options => options.AddPolicy("MarketPulseClient", policy =>
{
    policy.WithOrigins(clientOrigins)
        .AllowAnyHeader()
        .AllowAnyMethod()
        .AllowCredentials();
}));

builder.Services.AddOpenApi();
builder.Services.AddDbContext<MarketPulseDbContext>(options =>
    options.UseSqlite(builder.Configuration.GetConnectionString("DefaultConnection")));
builder.Services.AddScoped<TenantContext>();
builder.Services.AddScoped<ITenantContext>(services => services.GetRequiredService<TenantContext>());
builder.Services.AddScoped<IPasswordService, PasswordService>();
builder.Services.AddScoped<IEmailVerificationService, EmailVerificationService>();
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddScoped<IEmailSender, DevelopmentEmailSender>();
}
else
{
    var smtpConfigured = !string.IsNullOrWhiteSpace(builder.Configuration["Smtp:Host"]) &&
                         !string.IsNullOrWhiteSpace(builder.Configuration["Smtp:FromAddress"]) &&
                         builder.Configuration.GetValue<bool>("Smtp:UseTls");
    if (!smtpConfigured)
        throw new InvalidOperationException(
            "Configure TLS-enabled SMTP or another production IEmailSender before running outside Development.");
    builder.Services.AddScoped<IEmailSender, SmtpEmailSender>();
}
builder.Services.AddScoped<IRefreshTokenService, RefreshTokenService>();
builder.Services.AddScoped<IAccessTokenService, AccessTokenService>();

var app = builder.Build();
if (!app.Environment.IsDevelopment())
    app.UseHsts();
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    using var scope = app.Services.CreateScope();
    var dbContext = scope.ServiceProvider.GetRequiredService<MarketPulseDbContext>();
    await TenancySeeder.SeedAsync(dbContext);
}

app.UseHttpsRedirection();
app.UseCors("MarketPulseClient");
app.UseRateLimiter();
app.UseAuthentication();
app.UseMiddleware<TenantResolutionMiddleware>();
app.UseAuthorization();
app.MapControllers();
app.Run();

static void ConfigureOpenIdConnect(
    OpenIdConnectOptions options,
    string authority,
    string clientId,
    string clientSecret,
    string callbackPath,
    IConfiguration configuration)
{
    options.Authority = authority;
    options.ClientId = clientId;
    options.ClientSecret = clientSecret;
    options.CallbackPath = callbackPath;
    options.SignInScheme = "MarketPulse.External";
    options.ResponseType = "code";
    options.UsePkce = true;
    options.SaveTokens = false;
    options.GetClaimsFromUserInfoEndpoint = false;
    options.RequireHttpsMetadata = true;
    options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.Always;
    options.CorrelationCookie.HttpOnly = true;
    options.CorrelationCookie.SameSite = SameSiteMode.None;
    options.NonceCookie.SecurePolicy = CookieSecurePolicy.Always;
    options.NonceCookie.HttpOnly = true;
    options.NonceCookie.SameSite = SameSiteMode.None;
    options.MapInboundClaims = false;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidAudience = clientId,
        ValidateLifetime = true,
        NameClaimType = "name"
    };
    options.Scope.Clear();
    options.Scope.Add("openid");
    options.Scope.Add("profile");
    options.Scope.Add("email");
    options.Events.OnRemoteFailure = context =>
    {
        context.HandleResponse();
        context.Response.Redirect(IdentitySecurity.ClientLink(configuration, "/login?external=failed"));
        return Task.CompletedTask;
    };
}
