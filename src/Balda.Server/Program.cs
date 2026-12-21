using Azure.Identity;
using Balda.Application.Handlers;
using Balda.Contracts;
using Balda.Domain.Ports;
using Balda.Infrastructure;
using Balda.Infrastructure.Dictionary;
using Balda.Server.Auth;
using Balda.Server.Endpoints;
using Balda.Server.Realtime;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Azure.Monitor.OpenTelemetry.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

builder.Services.AddProblemDetails();

// Clean Architecture wiring
builder.Services.AddBaldaInfrastructure(builder.Configuration);
builder.Services.AddBaldaAuth(builder.Configuration, builder.Environment);

// Persist Data Protection keys to Azure Blob Storage so App Service F1 idle recycles never invalidate cookies.
if (string.Equals(builder.Configuration["Storage:Provider"], "AzureBlob", StringComparison.OrdinalIgnoreCase))
{
    var blobUri = builder.Configuration["Storage:BlobServiceUri"]!;
    var keyUri = new Uri($"{blobUri.TrimEnd('/')}/dataprotection/keys.xml");
    builder.Services.AddDataProtection()
        .SetApplicationName("Balda")
        .PersistKeysToAzureBlobStorage(keyUri, new DefaultAzureCredential());
}

// Application handlers
builder.Services.AddScoped<CreateGameHandler>();
builder.Services.AddScoped<SubmitMoveHandler>();
builder.Services.AddScoped<ResolveProposalHandler>();
builder.Services.AddScoped<PassTurnHandler>();
builder.Services.AddScoped<ResignGameHandler>();
builder.Services.AddScoped<DeleteGameHandler>();
builder.Services.AddScoped<GameChatHandler>();
builder.Services.AddScoped<WordDefinitionHandler>();
builder.Services.AddScoped<GetLobbyHandler>();
builder.Services.AddScoped<GetGameHandler>();
builder.Services.AddScoped<HouseDictionaryHandler>();
builder.Services.AddScoped<PushSubscriptionHandler>();
builder.Services.AddScoped<PlayerProfileHandler>();

// SignalR (in-process by default for $0/mo on App Service F1; optional Azure SignalR Service toggle).
var signalRBuilder = builder.Services.AddSignalR();
var azureSignalRConnection = builder.Configuration["Azure:SignalR:ConnectionString"];
if (!string.IsNullOrWhiteSpace(azureSignalRConnection))
{
    signalRBuilder.AddAzureSignalR(azureSignalRConnection);
}

builder.Services.AddSingleton<IGameNotifier, SignalRGameNotifier>();

// OpenTelemetry tracing & metrics (filters out /healthz).
var otelBuilder = builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing
        .AddAspNetCoreInstrumentation(options =>
            options.Filter = ctx => !ctx.Request.Path.StartsWithSegments("/healthz"))
        .AddHttpClientInstrumentation())
    .WithMetrics(metrics => metrics
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation());

if (!string.IsNullOrWhiteSpace(builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"]))
{
    otelBuilder.UseAzureMonitor();
}

var app = builder.Build();

await app.Services.GetRequiredService<OverlayRussianWordDictionary>().InitializeAsync();

app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler();
    app.UseHsts();
}

app.UseHttpsRedirection();

var noCacheStaticFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{
    "service-worker.js",
    "service-worker-assets.js",
    "index.html",
    "manifest.webmanifest",
};

app.Use(async (context, next) =>
{
    context.Response.OnStarting(() =>
    {
        if (context.Response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true)
        {
            context.Response.Headers.CacheControl = "no-cache";
        }

        return Task.CompletedTask;
    });

    await next();
});

app.UseBlazorFrameworkFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        if (noCacheStaticFiles.Contains(ctx.File.Name))
        {
            ctx.Context.Response.Headers.CacheControl = "no-cache";
        }
    },
});

app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();

app.MapBaldaEndpoints(app.Configuration);
app.MapHub<GameHub>(BaldaConstants.GameHubPath);
app.MapFallbackToFile("index.html");

app.Run();

public partial class Program;
