
namespace MarketPulse.Client.Services;

public sealed class ApiClient
{
    public HttpClient Http { get; }

    public ApiClient(IHttpClientFactory factory)
    {
        Http = factory.CreateClient("ApiClient");
    }
}
