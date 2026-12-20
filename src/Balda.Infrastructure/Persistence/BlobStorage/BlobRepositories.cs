using System.Net;
using System.Text.Json;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Balda.Domain.Model;
using Balda.Domain.Ports;

namespace Balda.Infrastructure.Persistence.BlobStorage;

internal static class BlobContainers
{
    public const string Games = "games";
    public const string Dictionary = "dictionary";
    public const string Push = "push";
    public const string DataProtection = "dataprotection";
}

public sealed class BlobGameRepository(BlobServiceClient blobServiceClient) : IGameRepository
{
    private const string IndexBlobName = "index.json";
    private const int MaxIndexRetries = 3;

    private readonly BlobContainerClient _container = blobServiceClient.GetBlobContainerClient(BlobContainers.Games);

    public async Task<StoredDocument<Game>?> GetAsync(GameId id, CancellationToken cancellationToken = default)
    {
        var blob = _container.GetBlobClient(GetGameBlobName(id));
        try
        {
            var response = await blob.DownloadContentAsync(cancellationToken);
            var doc = response.Value.Content.ToObjectFromJson<GameDocument>(PersistenceJson.Options);
            if (doc is null)
            {
                return null;
            }

            return new StoredDocument<Game>(
                PersistenceMapper.FromDocument(doc),
                response.Value.Details.ETag.ToString());
        }
        catch (RequestFailedException ex) when (ex.Status == (int)HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<string> CreateAsync(Game game, CancellationToken cancellationToken = default)
    {
        await _container.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
        var blob = _container.GetBlobClient(GetGameBlobName(game.Id));
        var payload = BinaryData.FromObjectAsJson(PersistenceMapper.ToDocument(game), PersistenceJson.Options);

        try
        {
            var result = await blob.UploadAsync(
                payload,
                new BlobUploadOptions
                {
                    HttpHeaders = new BlobHttpHeaders { ContentType = "application/json; charset=utf-8" },
                    Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All },
                },
                cancellationToken);

            await UpsertSummaryWithRetryAsync(game, cancellationToken);
            return result.Value.ETag.ToString();
        }
        catch (RequestFailedException ex) when (ex.Status is (int)HttpStatusCode.Conflict or (int)HttpStatusCode.PreconditionFailed)
        {
            throw new ConcurrencyConflictException($"Game '{game.Id}' already exists.", ex);
        }
    }

    public async Task<string> SaveAsync(Game game, string expectedETag, CancellationToken cancellationToken = default)
    {
        var blob = _container.GetBlobClient(GetGameBlobName(game.Id));
        var payload = BinaryData.FromObjectAsJson(PersistenceMapper.ToDocument(game), PersistenceJson.Options);

        try
        {
            var result = await blob.UploadAsync(
                payload,
                new BlobUploadOptions
                {
                    HttpHeaders = new BlobHttpHeaders { ContentType = "application/json; charset=utf-8" },
                    Conditions = new BlobRequestConditions { IfMatch = new ETag(expectedETag) },
                },
                cancellationToken);

            await UpsertSummaryWithRetryAsync(game, cancellationToken);
            return result.Value.ETag.ToString();
        }
        catch (RequestFailedException ex) when (ex.Status == (int)HttpStatusCode.PreconditionFailed)
        {
            throw new ConcurrencyConflictException($"Game '{game.Id}' was modified concurrently.", ex);
        }
    }

    public async Task<bool> DeleteAsync(GameId id, CancellationToken cancellationToken = default)
    {
        var blob = _container.GetBlobClient(GetGameBlobName(id));
        var deleted = await blob.DeleteIfExistsAsync(cancellationToken: cancellationToken);
        await RemoveSummaryWithRetryAsync(id, cancellationToken);
        return deleted.Value;
    }

    public async Task<IReadOnlyList<GameSummary>> ListSummariesAsync(CancellationToken cancellationToken = default)
    {
        var blob = _container.GetBlobClient(IndexBlobName);
        try
        {
            var response = await blob.DownloadContentAsync(cancellationToken);
            var index = response.Value.Content.ToObjectFromJson<GameIndexDocument>(PersistenceJson.Options);
            if (index is null)
            {
                return [];
            }

            return index.Items.Values
                .Select(PersistenceMapper.FromSummaryDocument)
                .ToArray();
        }
        catch (RequestFailedException ex) when (ex.Status == (int)HttpStatusCode.NotFound)
        {
            return [];
        }
    }

    private async Task UpsertSummaryWithRetryAsync(Game game, CancellationToken cancellationToken)
    {
        var blob = _container.GetBlobClient(IndexBlobName);
        var summary = PersistenceMapper.ToSummaryDocument(game);

        for (var attempt = 0; attempt < MaxIndexRetries; attempt++)
        {
            GameIndexDocument index;
            ETag? etag = null;

            try
            {
                var response = await blob.DownloadContentAsync(cancellationToken);
                index = response.Value.Content.ToObjectFromJson<GameIndexDocument>(PersistenceJson.Options)
                    ?? new GameIndexDocument();
                etag = response.Value.Details.ETag;
            }
            catch (RequestFailedException ex) when (ex.Status == (int)HttpStatusCode.NotFound)
            {
                index = new GameIndexDocument();
            }

            if (index.Items.TryGetValue(game.Id.Value, out var existing) && existing.Version > game.Version)
            {
                // Monotonic fencing: ignore older snapshot writes into the lobby index.
                return;
            }

            index.Items[game.Id.Value] = summary;
            var payload = BinaryData.FromObjectAsJson(index, PersistenceJson.Options);
            var conditions = etag.HasValue
                ? new BlobRequestConditions { IfMatch = etag.Value }
                : new BlobRequestConditions { IfNoneMatch = ETag.All };

            try
            {
                await blob.UploadAsync(
                    payload,
                    new BlobUploadOptions
                    {
                        HttpHeaders = new BlobHttpHeaders { ContentType = "application/json; charset=utf-8" },
                        Conditions = conditions,
                    },
                    cancellationToken);
                return;
            }
            catch (RequestFailedException ex) when (ex.Status is (int)HttpStatusCode.PreconditionFailed or (int)HttpStatusCode.Conflict)
            {
                if (attempt == MaxIndexRetries - 1)
                {
                    throw new ConcurrencyConflictException("Failed to update game index after retries.", ex);
                }
            }
        }
    }

    private async Task RemoveSummaryWithRetryAsync(GameId id, CancellationToken cancellationToken)
    {
        var blob = _container.GetBlobClient(IndexBlobName);
        for (var attempt = 0; attempt < MaxIndexRetries; attempt++)
        {
            GameIndexDocument index;
            ETag? etag;

            try
            {
                var response = await blob.DownloadContentAsync(cancellationToken);
                index = response.Value.Content.ToObjectFromJson<GameIndexDocument>(PersistenceJson.Options)
                    ?? new GameIndexDocument();
                etag = response.Value.Details.ETag;
            }
            catch (RequestFailedException ex) when (ex.Status == (int)HttpStatusCode.NotFound)
            {
                return;
            }

            if (!index.Items.Remove(id.Value))
            {
                return;
            }

            var payload = BinaryData.FromObjectAsJson(index, PersistenceJson.Options);
            try
            {
                await blob.UploadAsync(
                    payload,
                    new BlobUploadOptions
                    {
                        HttpHeaders = new BlobHttpHeaders { ContentType = "application/json; charset=utf-8" },
                        Conditions = new BlobRequestConditions { IfMatch = etag.Value },
                    },
                    cancellationToken);
                return;
            }
            catch (RequestFailedException ex) when (ex.Status is (int)HttpStatusCode.PreconditionFailed or (int)HttpStatusCode.Conflict)
            {
                if (attempt == MaxIndexRetries - 1)
                {
                    throw new ConcurrencyConflictException("Failed to remove game from index after retries.", ex);
                }
            }
        }
    }

    private static string GetGameBlobName(GameId id) => $"game-{id.Value}.json";
}

public sealed class BlobHouseDictionaryStore(BlobServiceClient blobServiceClient) : IHouseDictionaryStore
{
    private const string BlobName = "house-words.json";
    private const int MaxRetries = 3;

    private readonly BlobContainerClient _container = blobServiceClient.GetBlobContainerClient(BlobContainers.Dictionary);

    public async Task<IReadOnlyList<string>> GetWordsAsync(CancellationToken cancellationToken = default)
    {
        var (doc, _) = await ReadAsync(cancellationToken);
        return doc.Words.OrderBy(w => w, StringComparer.Ordinal).ToArray();
    }

    public async Task<bool> ContainsAsync(string normalizedWord, CancellationToken cancellationToken = default)
    {
        var (doc, _) = await ReadAsync(cancellationToken);
        return doc.Words.Contains(normalizedWord, StringComparer.Ordinal);
    }

    public Task AddWordAsync(string normalizedWord, CancellationToken cancellationToken = default) =>
        UpdateWithRetryAsync(words => words.Add(normalizedWord), cancellationToken);

    public Task RemoveWordAsync(string normalizedWord, CancellationToken cancellationToken = default) =>
        UpdateWithRetryAsync(words => words.Remove(normalizedWord), cancellationToken);

    private async Task UpdateWithRetryAsync(Func<HashSet<string>, bool> mutate, CancellationToken cancellationToken)
    {
        await _container.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
        var blob = _container.GetBlobClient(BlobName);

        for (var attempt = 0; attempt < MaxRetries; attempt++)
        {
            var (doc, etag) = await ReadAsync(cancellationToken);
            var words = new HashSet<string>(doc.Words, StringComparer.Ordinal);
            if (!mutate(words))
            {
                return;
            }

            var updated = new HouseDictionaryDocument
            {
                Words = words.OrderBy(w => w, StringComparer.Ordinal).ToList(),
            };

            var payload = BinaryData.FromObjectAsJson(updated, PersistenceJson.Options);
            var conditions = etag.HasValue
                ? new BlobRequestConditions { IfMatch = etag.Value }
                : new BlobRequestConditions { IfNoneMatch = ETag.All };

            try
            {
                await blob.UploadAsync(
                    payload,
                    new BlobUploadOptions
                    {
                        HttpHeaders = new BlobHttpHeaders { ContentType = "application/json; charset=utf-8" },
                        Conditions = conditions,
                    },
                    cancellationToken);
                return;
            }
            catch (RequestFailedException ex) when (ex.Status is (int)HttpStatusCode.PreconditionFailed or (int)HttpStatusCode.Conflict)
            {
                if (attempt == MaxRetries - 1)
                {
                    throw new ConcurrencyConflictException("Failed to update house dictionary after retries.", ex);
                }
            }
        }
    }

    private async Task<(HouseDictionaryDocument Document, ETag? ETag)> ReadAsync(CancellationToken cancellationToken)
    {
        var blob = _container.GetBlobClient(BlobName);
        try
        {
            var response = await blob.DownloadContentAsync(cancellationToken);
            var doc = response.Value.Content.ToObjectFromJson<HouseDictionaryDocument>(PersistenceJson.Options)
                ?? new HouseDictionaryDocument();
            return (doc, response.Value.Details.ETag);
        }
        catch (RequestFailedException ex) when (ex.Status == (int)HttpStatusCode.NotFound)
        {
            return (new HouseDictionaryDocument(), null);
        }
    }
}

public sealed class BlobPushSubscriptionStore(BlobServiceClient blobServiceClient) : IPushSubscriptionStore
{
    private const int MaxRetries = 3;
    private readonly BlobContainerClient _container = blobServiceClient.GetBlobContainerClient(BlobContainers.Push);

    public async Task<IReadOnlyList<PushSubscriptionRecord>> GetForPlayerAsync(
        PlayerId playerId,
        CancellationToken cancellationToken = default)
    {
        var (doc, _) = await ReadAsync(playerId, cancellationToken);
        return doc.Subscriptions
            .Select(s => new PushSubscriptionRecord(s.Endpoint, s.P256dh, s.Auth, s.CreatedAtUtc))
            .ToArray();
    }

    public Task UpsertAsync(
        PlayerId playerId,
        PushSubscriptionRecord subscription,
        CancellationToken cancellationToken = default) =>
        UpdateWithRetryAsync(playerId, list =>
        {
            list.RemoveAll(s => string.Equals(s.Endpoint, subscription.Endpoint, StringComparison.Ordinal));
            list.Add(new PushSubscriptionDocument
            {
                Endpoint = subscription.Endpoint,
                P256dh = subscription.P256dh,
                Auth = subscription.Auth,
                CreatedAtUtc = subscription.CreatedAtUtc,
            });
            return true;
        }, cancellationToken);

    public Task DeleteByEndpointAsync(
        PlayerId playerId,
        string endpoint,
        CancellationToken cancellationToken = default) =>
        UpdateWithRetryAsync(playerId, list =>
            list.RemoveAll(s => string.Equals(s.Endpoint, endpoint, StringComparison.Ordinal)) > 0,
            cancellationToken);

    private async Task UpdateWithRetryAsync(
        PlayerId playerId,
        Func<List<PushSubscriptionDocument>, bool> mutate,
        CancellationToken cancellationToken)
    {
        await _container.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
        var blob = _container.GetBlobClient(GetBlobName(playerId));

        for (var attempt = 0; attempt < MaxRetries; attempt++)
        {
            var (doc, etag) = await ReadAsync(playerId, cancellationToken);
            if (!mutate(doc.Subscriptions))
            {
                return;
            }

            var payload = BinaryData.FromObjectAsJson(doc, PersistenceJson.Options);
            var conditions = etag.HasValue
                ? new BlobRequestConditions { IfMatch = etag.Value }
                : new BlobRequestConditions { IfNoneMatch = ETag.All };

            try
            {
                await blob.UploadAsync(
                    payload,
                    new BlobUploadOptions
                    {
                        HttpHeaders = new BlobHttpHeaders { ContentType = "application/json; charset=utf-8" },
                        Conditions = conditions,
                    },
                    cancellationToken);
                return;
            }
            catch (RequestFailedException ex) when (ex.Status is (int)HttpStatusCode.PreconditionFailed or (int)HttpStatusCode.Conflict)
            {
                if (attempt == MaxRetries - 1)
                {
                    throw new ConcurrencyConflictException("Failed to update push subscriptions after retries.", ex);
                }
            }
        }
    }

    private async Task<(PushSubscriptionsDocument Document, ETag? ETag)> ReadAsync(
        PlayerId playerId,
        CancellationToken cancellationToken)
    {
        var blob = _container.GetBlobClient(GetBlobName(playerId));
        try
        {
            var response = await blob.DownloadContentAsync(cancellationToken);
            var doc = JsonSerializer.Deserialize<PushSubscriptionsDocument>(
                response.Value.Content.ToMemory().Span,
                PersistenceJson.Options) ?? new PushSubscriptionsDocument();
            return (doc, response.Value.Details.ETag);
        }
        catch (RequestFailedException ex) when (ex.Status == (int)HttpStatusCode.NotFound)
        {
            return (new PushSubscriptionsDocument(), null);
        }
    }

    private static string GetBlobName(PlayerId playerId)
    {
        var safe = Convert.ToHexStringLower(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(playerId.Value)));
        return $"subs-{safe[..24]}.json";
    }
}

public sealed class BlobPlayerProfileStore(BlobServiceClient blobServiceClient) : IPlayerProfileStore
{
    private const string BlobName = "profiles.json";
    private const int MaxRetries = 3;

    private readonly BlobContainerClient _container = blobServiceClient.GetBlobContainerClient(BlobContainers.Dictionary);

    public async Task<IReadOnlyDictionary<PlayerSlot, PlayerCustomization>> GetCustomizationsAsync(
        CancellationToken cancellationToken = default)
    {
        var (doc, _) = await ReadAsync(cancellationToken);
        var result = new Dictionary<PlayerSlot, PlayerCustomization>();
        foreach (var slot in new[] { PlayerSlot.Player1, PlayerSlot.Player2 })
        {
            var key = ((int)slot).ToString(System.Globalization.CultureInfo.InvariantCulture);
            doc.DisplayNames.TryGetValue(key, out var name);
            doc.Colors.TryGetValue(key, out var color);
            if (!string.IsNullOrWhiteSpace(name) || !string.IsNullOrWhiteSpace(color))
            {
                result[slot] = new PlayerCustomization(name, color);
            }
        }

        return result;
    }

    public Task SetDisplayNameAsync(
        PlayerSlot slot,
        string displayName,
        CancellationToken cancellationToken = default) =>
        UpdateWithRetryAsync(doc =>
        {
            var slotKey = ((int)slot).ToString(System.Globalization.CultureInfo.InvariantCulture);
            doc.DisplayNames[slotKey] = displayName;
        }, cancellationToken);

    public Task SetColorKeyAsync(
        PlayerSlot slot,
        string colorKey,
        CancellationToken cancellationToken = default) =>
        UpdateWithRetryAsync(doc =>
        {
            var slotKey = ((int)slot).ToString(System.Globalization.CultureInfo.InvariantCulture);
            doc.Colors[slotKey] = colorKey;
        }, cancellationToken);

    private async Task UpdateWithRetryAsync(Action<PlayerProfilesDocument> mutate, CancellationToken cancellationToken)
    {
        await _container.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
        var blob = _container.GetBlobClient(BlobName);

        for (var attempt = 0; attempt < MaxRetries; attempt++)
        {
            var (doc, etag) = await ReadAsync(cancellationToken);
            mutate(doc);

            var payload = BinaryData.FromObjectAsJson(doc, PersistenceJson.Options);
            var conditions = etag.HasValue
                ? new BlobRequestConditions { IfMatch = etag.Value }
                : new BlobRequestConditions { IfNoneMatch = ETag.All };

            try
            {
                await blob.UploadAsync(
                    payload,
                    new BlobUploadOptions
                    {
                        HttpHeaders = new BlobHttpHeaders { ContentType = "application/json; charset=utf-8" },
                        Conditions = conditions,
                    },
                    cancellationToken);
                return;
            }
            catch (RequestFailedException ex) when (ex.Status is (int)HttpStatusCode.PreconditionFailed or (int)HttpStatusCode.Conflict)
            {
                if (attempt == MaxRetries - 1)
                {
                    throw new ConcurrencyConflictException("Failed to update player profiles after retries.", ex);
                }
            }
        }
    }

    private async Task<(PlayerProfilesDocument Document, ETag? ETag)> ReadAsync(CancellationToken cancellationToken)
    {
        var blob = _container.GetBlobClient(BlobName);
        try
        {
            var response = await blob.DownloadContentAsync(cancellationToken);
            var doc = response.Value.Content.ToObjectFromJson<PlayerProfilesDocument>(PersistenceJson.Options)
                ?? new PlayerProfilesDocument();
            return (doc, response.Value.Details.ETag);
        }
        catch (RequestFailedException ex) when (ex.Status == (int)HttpStatusCode.NotFound)
        {
            return (new PlayerProfilesDocument(), null);
        }
    }
}

public sealed class BlobGameChatRepository(BlobServiceClient blobServiceClient) : IGameChatRepository
{
    private const int MaxRetries = 3;
    private readonly BlobContainerClient _container = blobServiceClient.GetBlobContainerClient(BlobContainers.Games);

    public async Task<IReadOnlyList<ChatMessage>> GetMessagesAsync(
        GameId gameId,
        CancellationToken cancellationToken = default)
    {
        var (doc, _) = await ReadAsync(gameId, cancellationToken);
        return doc.Messages
            .Select(m => new ChatMessage(m.MessageId, gameId, (PlayerSlot)m.SenderSlot, m.Text, m.SentAtUtc))
            .ToArray();
    }

    public async Task<ChatMessage> AppendAsync(
        ChatMessage message,
        CancellationToken cancellationToken = default)
    {
        await _container.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
        var blob = _container.GetBlobClient(GetBlobName(message.GameId));

        for (var attempt = 0; attempt < MaxRetries; attempt++)
        {
            var (doc, etag) = await ReadAsync(message.GameId, cancellationToken);
            var existing = doc.Messages.FirstOrDefault(m => m.MessageId == message.MessageId);
            if (existing is not null)
            {
                return new ChatMessage(
                    existing.MessageId,
                    message.GameId,
                    (PlayerSlot)existing.SenderSlot,
                    existing.Text,
                    existing.SentAtUtc);
            }

            doc.Messages.Add(new ChatMessageDocument
            {
                MessageId = message.MessageId,
                SenderSlot = (int)message.SenderSlot,
                Text = message.Text,
                SentAtUtc = message.SentAtUtc,
            });

            if (doc.Messages.Count > ChatRules.MaxStoredMessages)
            {
                doc.Messages.RemoveRange(0, doc.Messages.Count - ChatRules.MaxStoredMessages);
            }

            var payload = BinaryData.FromObjectAsJson(doc, PersistenceJson.Options);
            var conditions = etag.HasValue
                ? new BlobRequestConditions { IfMatch = etag.Value }
                : new BlobRequestConditions { IfNoneMatch = ETag.All };

            try
            {
                await blob.UploadAsync(
                    payload,
                    new BlobUploadOptions
                    {
                        HttpHeaders = new BlobHttpHeaders { ContentType = "application/json; charset=utf-8" },
                        Conditions = conditions,
                    },
                    cancellationToken);
                return message;
            }
            catch (RequestFailedException ex) when (ex.Status is (int)HttpStatusCode.PreconditionFailed or (int)HttpStatusCode.Conflict)
            {
                if (attempt == MaxRetries - 1)
                {
                    throw new ConcurrencyConflictException("Failed to append chat message after retries.", ex);
                }
            }
        }

        return message;
    }

    public async Task DeleteAsync(GameId gameId, CancellationToken cancellationToken = default)
    {
        var blob = _container.GetBlobClient(GetBlobName(gameId));
        await blob.DeleteIfExistsAsync(cancellationToken: cancellationToken);
    }

    private async Task<(GameChatDocument Document, ETag? ETag)> ReadAsync(
        GameId gameId,
        CancellationToken cancellationToken)
    {
        var blob = _container.GetBlobClient(GetBlobName(gameId));
        try
        {
            var response = await blob.DownloadContentAsync(cancellationToken);
            var doc = response.Value.Content.ToObjectFromJson<GameChatDocument>(PersistenceJson.Options)
                ?? new GameChatDocument();
            return (doc, response.Value.Details.ETag);
        }
        catch (RequestFailedException ex) when (ex.Status == (int)HttpStatusCode.NotFound)
        {
            return (new GameChatDocument(), null);
        }
    }

    private static string GetBlobName(GameId gameId) => $"chat-{gameId.Value}.json";
}
