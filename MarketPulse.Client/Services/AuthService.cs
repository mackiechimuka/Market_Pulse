
using System.Net.Http.Json;
using Microsoft.AspNetCore.Components.WebAssembly.Http;

namespace MarketPulse.Client.Services;

public sealed class AuthService
{
    private readonly HttpClient _httpClient;

    public string? AccessToken { get; private set; }
    public IReadOnlyList<OrganizationSession> Organizations { get; private set; } = [];
    public string? SelectedOrganizationSlug { get; private set; }
    public bool IsSessionInitialized { get; private set; }
    public bool IsAuthenticated => !string.IsNullOrWhiteSpace(AccessToken);

    public event Action? AccessTokenChanged;
    public string ExternalLoginUrl(string provider) =>
        new Uri(_httpClient.BaseAddress!, $"api/identity/external/{Uri.EscapeDataString(provider)}/login").ToString();

    public void CompleteSessionInitialization()
    {
        IsSessionInitialized = true;
        AccessTokenChanged?.Invoke();
    }

    public AuthService(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<bool> LoginAsync(
        string email,
        string password,
        bool rememberMe = false,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "api/identity/auth/login")
        {
            Content = JsonContent.Create(
                new LoginRequest(email, password, rememberMe))
        };

        request.SetBrowserRequestCredentials(
            BrowserRequestCredentials.Include);

        using var response = await _httpClient.SendAsync(
            request,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            SetAccessToken(null);
            return false;
        }

        var result = await response.Content.ReadFromJsonAsync<AuthResponse>(
            cancellationToken: cancellationToken);

        SetSession(result);

        return !string.IsNullOrWhiteSpace(AccessToken);
    }

    public async Task<ExternalProvidersResponse> GetExternalProvidersAsync(
        CancellationToken cancellationToken = default)
    {
        return await _httpClient.GetFromJsonAsync<ExternalProvidersResponse>(
                   "api/identity/external/providers", cancellationToken)
               ?? new ExternalProvidersResponse(false, false);
    }

    public async Task<ApiOperationResult> CompleteExternalOrganizationAsync(
        string organizationName,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "api/identity/auth/complete-external-registration")
        {
            Content = JsonContent.Create(new OrganizationRegistrationRequest(organizationName))
        };
        return await SendMessageRequestAsync(request, cancellationToken);
    }

    public Task<ApiOperationResult> RequestPasswordRecoveryAsync(string email,
        CancellationToken cancellationToken = default) => SendMessageRequestAsync(
        new HttpRequestMessage(HttpMethod.Post, "api/identity/password-recovery/request")
        { Content = JsonContent.Create(new EmailVerificationRequest(email)) }, cancellationToken);

    public Task<ApiOperationResult> ConfirmPasswordRecoveryAsync(string token, string password,
        CancellationToken cancellationToken = default) => SendMessageRequestAsync(
        new HttpRequestMessage(HttpMethod.Post, "api/identity/password-recovery/confirm")
        { Content = JsonContent.Create(new PasswordRecoveryConfirmation(token, password)) }, cancellationToken);

    public async Task<ApiOperationResult> AcceptInvitationAsync(string token, string? fullName,
        string? password, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/identity/invitations/accept")
        { Content = JsonContent.Create(new InvitationAcceptanceRequest(token, fullName, password)) };
        request.SetBrowserRequestCredentials(BrowserRequestCredentials.Include);
        if (!string.IsNullOrWhiteSpace(AccessToken))
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", AccessToken);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        var result = await response.Content.ReadFromJsonAsync<InvitationAcceptanceResponse>(cancellationToken: cancellationToken);
        if (response.IsSuccessStatusCode && !string.IsNullOrWhiteSpace(result?.AccessToken))
            SetSession(new AuthResponse(result.AccessToken, result.TokenType ?? "Bearer", result.ExpiresIn ?? 900, result.Organizations ?? []));
        return new ApiOperationResult(response.IsSuccessStatusCode,
            result?.Message ?? (response.IsSuccessStatusCode ? "Invitation accepted." : "The invitation could not be accepted."));
    }

    public void SelectOrganization(string? slug)
    {
        if (slug is not null && !Organizations.Any(item =>
                string.Equals(item.Slug, slug, StringComparison.OrdinalIgnoreCase)))
            return;
        SelectedOrganizationSlug = slug;
        AccessTokenChanged?.Invoke();
    }

    public Task<ApiOperationResult> RegisterAsync(
        string fullName,
        string email,
        string organizationName,
        string password,
        CancellationToken cancellationToken = default)
    {
        var request = new HttpRequestMessage(
            HttpMethod.Post,
            "api/identity/auth/register")
        {
            Content = JsonContent.Create(new RegistrationRequest(
                fullName,
                email,
                organizationName,
                password))
        };

        return SendMessageRequestAsync(request, cancellationToken);
    }

    public Task<ApiOperationResult> ConfirmEmailAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        var request = new HttpRequestMessage(
            HttpMethod.Post,
            "api/identity/email-verification/confirm")
        {
            Content = JsonContent.Create(new VerificationRequest(token))
        };

        return SendMessageRequestAsync(request, cancellationToken);
    }

    public Task<ApiOperationResult> RequestEmailVerificationAsync(
        string email,
        CancellationToken cancellationToken = default)
    {
        var request = new HttpRequestMessage(
            HttpMethod.Post,
            "api/identity/email-verification/request")
        {
            Content = JsonContent.Create(new EmailVerificationRequest(email))
        };

        return SendMessageRequestAsync(request, cancellationToken);
    }

    public async Task<bool> RefreshAsync(
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "api/identity/auth/refresh");

        request.SetBrowserRequestCredentials(
            BrowserRequestCredentials.Include);

        using var response = await _httpClient.SendAsync(
            request,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            SetAccessToken(null);
            return false;
        }

        var result = await response.Content.ReadFromJsonAsync<AuthResponse>(
            cancellationToken: cancellationToken);

        SetSession(result);

        return !string.IsNullOrWhiteSpace(AccessToken);
    }

    public async Task LogoutAsync(
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "api/identity/auth/logout");

        request.SetBrowserRequestCredentials(
            BrowserRequestCredentials.Include);

        using var response = await _httpClient.SendAsync(
            request,
            cancellationToken);

        SetAccessToken(null);

        response.EnsureSuccessStatusCode();
    }

    private async Task<ApiOperationResult> SendMessageRequestAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        using (request)
        {
            request.SetBrowserRequestCredentials(
                BrowserRequestCredentials.Include);

            using var response = await _httpClient.SendAsync(
                request,
                cancellationToken);

            var result = await response.Content
                .ReadFromJsonAsync<ApiMessageResponse>(
                    cancellationToken: cancellationToken);

            var fallbackMessage = response.IsSuccessStatusCode
                ? "The request completed successfully."
                : "The request could not be completed.";

            return new ApiOperationResult(
                response.IsSuccessStatusCode,
                result?.Message ?? fallbackMessage);
        }
    }

    private void SetAccessToken(string? accessToken)
    {
        AccessToken = accessToken;
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            Organizations = [];
            SelectedOrganizationSlug = null;
        }
        AccessTokenChanged?.Invoke();
    }

    private void SetSession(AuthResponse? response)
    {
        Organizations = response?.Organizations ?? [];
        SelectedOrganizationSlug = Organizations.Count == 1
            ? Organizations[0].Slug
            : Organizations.Any(item => item.Slug == SelectedOrganizationSlug)
                ? SelectedOrganizationSlug
                : null;
        SetAccessToken(response?.AccessToken);
    }
}
