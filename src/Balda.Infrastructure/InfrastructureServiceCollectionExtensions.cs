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

namespace Balda.Infrastructure;

public static class InfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddBaldaInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<RussianWordDictionary>();
        services.AddSingleton<IWordDictionary>(sp => sp.GetRequiredService<RussianWordDictionary>());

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
            services.AddSingleton<IHouseDictionaryStore, BlobHouseDictionaryStore>();
            services.AddSingleton<IPushSubscriptionStore, BlobPushSubscriptionStore>();
            services.AddSingleton<IPlayerProfileStore, BlobPlayerProfileStore>();
        }
        else if (string.Equals(provider, "FileSystem", StringComparison.OrdinalIgnoreCase))
        {
            var localPath = configuration["Storage:LocalPath"] ?? "App_Data";
            services.AddSingleton<IGameRepository>(_ => new FileSystemGameRepository(localPath));
            services.AddSingleton<IHouseDictionaryStore>(_ => new FileSystemHouseDictionaryStore(localPath));
            services.AddSingleton<IPushSubscriptionStore>(_ => new FileSystemPushSubscriptionStore(localPath));
            services.AddSingleton<IPlayerProfileStore>(_ => new FileSystemPlayerProfileStore(localPath));
        }
        else
        {
            throw new InvalidOperationException($"Unsupported Storage:Provider '{provider}'. Use 'AzureBlob' or 'FileSystem'.");
        }

        return services;
    }
}
