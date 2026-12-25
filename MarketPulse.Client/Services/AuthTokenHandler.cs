
using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Components.WebAssembly.Http;

namespace MarketPulse.Client.Services;

public sealed class AuthTokenHandler : DelegatingHandler
{
    private readonly AuthService _authService;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    public AuthTokenHandler(AuthService authService)
    {
        _authService = authService;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        request.SetBrowserRequestCredentials(
            BrowserRequestCredentials.Include);

        var originalToken = _authService.AccessToken;

        if (!string.IsNullOrWhiteSpace(originalToken))
        {
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", originalToken);
        }
        if (!string.IsNullOrWhiteSpace(_authService.SelectedOrganizationSlug))
            request.Headers.TryAddWithoutValidation(
                "X-MarketPulse-Tenant", _authService.SelectedOrganizationSlug);

        // Preserve the request so it can be retried once.
        var retryRequest = await CloneRequestAsync(
            request, cancellationToken);

        var response = await base.SendAsync(request, cancellationToken);

        if (response.StatusCode != HttpStatusCode.Unauthorized ||
            string.IsNullOrWhiteSpace(originalToken))
        {
            retryRequest.Dispose();
            return response;
        }

        await _refreshLock.WaitAsync(cancellationToken);

        try
        {
            // Another request may already have refreshed the token.
            var currentToken = _authService.AccessToken;

            if (string.IsNullOrWhiteSpace(currentToken))
            {
                retryRequest.Dispose();
                return response;
            }

            if (currentToken == originalToken)
            {
                var refreshed = await _authService.RefreshAsync(
                    cancellationToken);

                if (!refreshed)
                {
                    retryRequest.Dispose();
                    return response;
                }

                currentToken = _authService.AccessToken;
            }

            if (string.IsNullOrWhiteSpace(currentToken))
            {
                retryRequest.Dispose();
                return response;
            }

            response.Dispose();

            retryRequest.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", currentToken);
            retryRequest.Headers.Remove("X-MarketPulse-Tenant");
            if (!string.IsNullOrWhiteSpace(_authService.SelectedOrganizationSlug))
                retryRequest.Headers.TryAddWithoutValidation(
                    "X-MarketPulse-Tenant", _authService.SelectedOrganizationSlug);

            return await base.SendAsync(retryRequest, cancellationToken);
        }
        catch
        {
            retryRequest.Dispose();
            response.Dispose();
            throw;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private static async Task<HttpRequestMessage> CloneRequestAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var clone = new HttpRequestMessage(request.Method, request.RequestUri)
        {
            Version = request.Version,
            VersionPolicy = request.VersionPolicy
        };

        foreach (var header in request.Headers)
        {
            clone.Headers.TryAddWithoutValidation(
                header.Key, header.Value);
        }

        foreach (var option in request.Options)
        {
            clone.Options.Set(new HttpRequestOptionsKey<object?>(option.Key),
                option.Value);
        }

        if (request.Content is not null)
        {
            var bytes = await request.Content.ReadAsByteArrayAsync(
                cancellationToken);

            clone.Content = new ByteArrayContent(bytes);

            foreach (var header in request.Content.Headers)
            {
                clone.Content.Headers.TryAddWithoutValidation(
                    header.Key, header.Value);
            }
        }

        clone.SetBrowserRequestCredentials(
            BrowserRequestCredentials.Include);

        return clone;
    }
}

