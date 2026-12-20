using Balda.Client;
using Balda.Client.Services;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

builder.Services.AddScoped(_ => new HttpClient
{
    BaseAddress = new Uri(builder.HostEnvironment.BaseAddress),
});

builder.Services.AddScoped<BaldaApiClient>();
builder.Services.AddScoped<GameHubService>();
builder.Services.AddScoped<BaldaJsInterop>();

var host = builder.Build();

var js = host.Services.GetRequiredService<BaldaJsInterop>();
await js.BindStorageThemeSyncAsync();

await host.RunAsync();
