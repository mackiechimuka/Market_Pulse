
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

using MarketPulse.Client;
using MarketPulse.Client.Services;


var builder = WebAssemblyHostBuilder.CreateDefault(args);

builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

var apiBaseAddress = new Uri("https://localhost:7027/");

// Direct client for login, refresh, and logout.
builder.Services.AddScoped(_ => new HttpClient
{
    BaseAddress = apiBaseAddress
});

builder.Services.AddScoped<AuthService>();
builder.Services.AddTransient<AuthTokenHandler>();


// Authenticated client for protected API requests.
builder.Services
 .AddHttpClient("ApiClient", client =>
 {
     client.BaseAddress = apiBaseAddress;
 })
 .AddHttpMessageHandler<AuthTokenHandler>();

builder.Services.AddScoped<ApiClient>();

await builder.Build().RunAsync();

