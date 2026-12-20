using Azure.Identity;
using Azure.Storage.Blobs;
using Balda.Domain.Ports;
using Balda.Infrastructure.Dictionary;
using Balda.Infrastructure.Persistence.BlobStorage;
using Balda.Infrastructure.Persistence.FileSystem;
using Balda.Infrastructure.Push;
using Balda.Infrastructure.Users;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Balda.Infrastructure;

public static class InfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddBaldaInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<RussianWordDictionary>();
        services.AddSingleton<OverlayRussianWordDictionary>(sp => new OverlayRussianWordDictionary(
            sp.GetRequiredService<RussianWordDictionary>(),
            sp.GetRequiredService<IConfiguration>(),
            sp.GetRequiredService<ILogger<OverlayRussianWordDictionary>>(),
            sp.GetService<BlobServiceClient>()));
        services.AddSingleton<IWordDictionary>(sp => sp.GetRequiredService<OverlayRussianWordDictionary>());
        services.AddSingleton<IWordDefinitionProvider>(sp => sp.GetRequiredService<OverlayRussianWordDictionary>());

        services.AddOptions<BaldaPlayersOptions>()
            .Bind(configuration.GetSection(BaldaPlayersOptions.SectionName));
        services.AddSingleton<IUserDirectory, ConfiguredUserDirectory>();

        services.AddOptions<VapidOptions>()
            .Bind(configuration.GetSection(VapidOptions.SectionName));
        services.AddHttpClient<IPushNotificationService, VapidPushNotificationService>();

        var provider = configuration["Storage:Provider"] ?? "FileSystem";
        if (string.Equals(provider, "AzureBlob", StringComparison.OrdinalIgnoreCase))
        {
            var blobUri = configuration["Storage:BlobServiceUri"];
            if (string.IsNullOrWhiteSpace(blobUri))
            {
                throw new InvalidOperationException(
                    "Storage:BlobServiceUri must be configured when Storage:Provider is 'AzureBlob'.");
            }

            services.AddSingleton(_ => new BlobServiceClient(new Uri(blobUri), new DefaultAzureCredential()));
            services.AddSingleton<IGameRepository, BlobGameRepository>();
            services.AddSingleton<IGameChatRepository, BlobGameChatRepository>();
            services.AddSingleton<IHouseDictionaryStore, BlobHouseDictionaryStore>();
            services.AddSingleton<IPushSubscriptionStore, BlobPushSubscriptionStore>();
            services.AddSingleton<IPlayerProfileStore, BlobPlayerProfileStore>();
        }
        else if (string.Equals(provider, "FileSystem", StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<IGameRepository>(sp =>
                new FileSystemGameRepository(sp.GetRequiredService<IConfiguration>()["Storage:LocalPath"] ?? "App_Data"));
            services.AddSingleton<IGameChatRepository>(sp =>
                new FileSystemGameChatRepository(sp.GetRequiredService<IConfiguration>()["Storage:LocalPath"] ?? "App_Data"));
            services.AddSingleton<IHouseDictionaryStore>(sp =>
                new FileSystemHouseDictionaryStore(sp.GetRequiredService<IConfiguration>()["Storage:LocalPath"] ?? "App_Data"));
            services.AddSingleton<IPushSubscriptionStore>(sp =>
                new FileSystemPushSubscriptionStore(sp.GetRequiredService<IConfiguration>()["Storage:LocalPath"] ?? "App_Data"));
            services.AddSingleton<IPlayerProfileStore>(sp =>
                new FileSystemPlayerProfileStore(sp.GetRequiredService<IConfiguration>()["Storage:LocalPath"] ?? "App_Data"));
        }
        else
        {
            throw new InvalidOperationException($"Unsupported Storage:Provider '{provider}'. Use 'AzureBlob' or 'FileSystem'.");
        }

        return services;
    }
}
