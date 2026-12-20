using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Balda.Domain.Model;
using Balda.Domain.Ports;

namespace Balda.Infrastructure.Persistence.FileSystem;

/// <summary>
/// Local JSON file repositories mirroring Azure Blob Storage ETag compare-and-set semantics.
/// Allows running and testing the full app locally with zero Azure account or Docker required.
/// </summary>
public sealed class FileSystemGameRepository : IGameRepository, IDisposable
{
    private readonly string _gamesDir;
    private readonly string _indexPath;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _indexLock = new(1, 1);

    public FileSystemGameRepository(string rootPath)
    {
        _gamesDir = Path.Combine(Path.GetFullPath(rootPath), "games");
        _indexPath = Path.Combine(_gamesDir, "index.json");
        Directory.CreateDirectory(_gamesDir);
    }

    public async Task<StoredDocument<Game>?> GetAsync(GameId id, CancellationToken cancellationToken = default)
    {
        var path = GetGamePath(id);
        var gate = GetLock(id.Value);
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
            var doc = JsonSerializer.Deserialize<GameDocument>(bytes, PersistenceJson.Options);
            if (doc is null)
            {
                return null;
            }

            return new StoredDocument<Game>(PersistenceMapper.FromDocument(doc), ComputeETag(bytes));
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<string> CreateAsync(Game game, CancellationToken cancellationToken = default)
    {
        var path = GetGamePath(game.Id);
        var gate = GetLock(game.Id.Value);
        string etag;
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (File.Exists(path))
            {
                throw new ConcurrencyConflictException($"Game '{game.Id}' already exists.");
            }

            var bytes = JsonSerializer.SerializeToUtf8Bytes(PersistenceMapper.ToDocument(game), PersistenceJson.Options);
            await AtomicWriteAsync(path, bytes, cancellationToken);
            etag = ComputeETag(bytes);
        }
        finally
        {
            gate.Release();
        }

        await UpsertSummaryAsync(game, cancellationToken);
        return etag;
    }

    public async Task<string> SaveAsync(Game game, string expectedETag, CancellationToken cancellationToken = default)
    {
        var path = GetGamePath(game.Id);
        var gate = GetLock(game.Id.Value);
        string etag;
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(path))
            {
                throw new ConcurrencyConflictException($"Game '{game.Id}' does not exist.");
            }

            var currentBytes = await File.ReadAllBytesAsync(path, cancellationToken);
            var currentETag = ComputeETag(currentBytes);
            if (!string.Equals(currentETag, expectedETag, StringComparison.Ordinal))
            {
                throw new ConcurrencyConflictException($"Game '{game.Id}' was modified concurrently.");
            }

            var bytes = JsonSerializer.SerializeToUtf8Bytes(PersistenceMapper.ToDocument(game), PersistenceJson.Options);
            await AtomicWriteAsync(path, bytes, cancellationToken);
            etag = ComputeETag(bytes);
        }
        finally
        {
            gate.Release();
        }

        await UpsertSummaryAsync(game, cancellationToken);
        return etag;
    }

    public async Task<bool> DeleteAsync(GameId id, CancellationToken cancellationToken = default)
    {
        var path = GetGamePath(id);
        var gate = GetLock(id.Value);
        bool existed;
        await gate.WaitAsync(cancellationToken);
        try
        {
            existed = File.Exists(path);
            if (existed)
            {
                File.Delete(path);
            }
        }
        finally
        {
            gate.Release();
        }

        await RemoveSummaryAsync(id, cancellationToken);
        return existed;
    }

    public async Task<IReadOnlyList<GameSummary>> ListSummariesAsync(CancellationToken cancellationToken = default)
    {
        await _indexLock.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(_indexPath))
            {
                return [];
            }

            var bytes = await File.ReadAllBytesAsync(_indexPath, cancellationToken);
            var index = JsonSerializer.Deserialize<GameIndexDocument>(bytes, PersistenceJson.Options);
            if (index is null)
            {
                return [];
            }

            return index.Items.Values
                .Select(PersistenceMapper.FromSummaryDocument)
                .ToArray();
        }
        finally
        {
            _indexLock.Release();
        }
    }

    private async Task UpsertSummaryAsync(Game game, CancellationToken cancellationToken)
    {
        await _indexLock.WaitAsync(cancellationToken);
        try
        {
            GameIndexDocument index;
            if (File.Exists(_indexPath))
            {
                var currentBytes = await File.ReadAllBytesAsync(_indexPath, cancellationToken);
                index = JsonSerializer.Deserialize<GameIndexDocument>(currentBytes, PersistenceJson.Options)
                    ?? new GameIndexDocument();
            }
            else
            {
                index = new GameIndexDocument();
            }

            if (index.Items.TryGetValue(game.Id.Value, out var existing) && existing.Version > game.Version)
            {
                return;
            }

            index.Items[game.Id.Value] = PersistenceMapper.ToSummaryDocument(game);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(index, PersistenceJson.Options);
            await AtomicWriteAsync(_indexPath, bytes, cancellationToken);
        }
        finally
        {
            _indexLock.Release();
        }
    }

    private async Task RemoveSummaryAsync(GameId id, CancellationToken cancellationToken)
    {
        await _indexLock.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(_indexPath))
            {
                return;
            }

            var currentBytes = await File.ReadAllBytesAsync(_indexPath, cancellationToken);
            var index = JsonSerializer.Deserialize<GameIndexDocument>(currentBytes, PersistenceJson.Options);
            if (index is null || !index.Items.Remove(id.Value))
            {
                return;
            }

            var bytes = JsonSerializer.SerializeToUtf8Bytes(index, PersistenceJson.Options);
            await AtomicWriteAsync(_indexPath, bytes, cancellationToken);
        }
        finally
        {
            _indexLock.Release();
        }
    }

    private string GetGamePath(GameId id) => Path.Combine(_gamesDir, $"game-{id.Value}.json");

    private SemaphoreSlim GetLock(string key) =>
        _locks.GetOrAdd(key, static _ => new SemaphoreSlim(1, 1));

    internal static string ComputeETag(byte[] bytes) =>
        $"\"{Convert.ToHexStringLower(SHA256.HashData(bytes))[..16]}\"";

    internal static async Task AtomicWriteAsync(string path, byte[] bytes, CancellationToken cancellationToken)
    {
        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        await File.WriteAllBytesAsync(tempPath, bytes, cancellationToken);
        File.Move(tempPath, path, overwrite: true);
    }

    public void Dispose()
    {
        _indexLock.Dispose();
        foreach (var gate in _locks.Values)
        {
            gate.Dispose();
        }
    }
}

public sealed class FileSystemHouseDictionaryStore : IHouseDictionaryStore, IDisposable
{
    private readonly string _filePath;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public FileSystemHouseDictionaryStore(string rootPath)
    {
        var dir = Path.Combine(Path.GetFullPath(rootPath), "dictionary");
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, "house-words.json");
    }

    public async Task<IReadOnlyList<string>> GetWordsAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var doc = await ReadCoreAsync(cancellationToken);
            return doc.Words.OrderBy(w => w, StringComparer.Ordinal).ToArray();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> ContainsAsync(string normalizedWord, CancellationToken cancellationToken = default)
    {
        var words = await GetWordsAsync(cancellationToken);
        return words.Contains(normalizedWord, StringComparer.Ordinal);
    }

    public async Task AddWordAsync(string normalizedWord, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var doc = await ReadCoreAsync(cancellationToken);
            var set = new HashSet<string>(doc.Words, StringComparer.Ordinal);
            if (!set.Add(normalizedWord))
            {
                return;
            }

            var updated = new HouseDictionaryDocument { Words = set.OrderBy(w => w, StringComparer.Ordinal).ToList() };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(updated, PersistenceJson.Options);
            await FileSystemGameRepository.AtomicWriteAsync(_filePath, bytes, cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task RemoveWordAsync(string normalizedWord, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var doc = await ReadCoreAsync(cancellationToken);
            var set = new HashSet<string>(doc.Words, StringComparer.Ordinal);
            if (!set.Remove(normalizedWord))
            {
                return;
            }

            var updated = new HouseDictionaryDocument { Words = set.OrderBy(w => w, StringComparer.Ordinal).ToList() };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(updated, PersistenceJson.Options);
            await FileSystemGameRepository.AtomicWriteAsync(_filePath, bytes, cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<HouseDictionaryDocument> ReadCoreAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_filePath))
        {
            return new HouseDictionaryDocument();
        }

        var bytes = await File.ReadAllBytesAsync(_filePath, cancellationToken);
        return JsonSerializer.Deserialize<HouseDictionaryDocument>(bytes, PersistenceJson.Options)
            ?? new HouseDictionaryDocument();
    }

    public void Dispose() => _lock.Dispose();
}

public sealed class FileSystemPushSubscriptionStore : IPushSubscriptionStore, IDisposable
{
    private readonly string _pushDir;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    public FileSystemPushSubscriptionStore(string rootPath)
    {
        _pushDir = Path.Combine(Path.GetFullPath(rootPath), "push");
        Directory.CreateDirectory(_pushDir);
    }

    public async Task<IReadOnlyList<PushSubscriptionRecord>> GetForPlayerAsync(
        PlayerId playerId,
        CancellationToken cancellationToken = default)
    {
        var path = GetPath(playerId);
        var gate = GetLock(path);
        await gate.WaitAsync(cancellationToken);
        try
        {
            var doc = await ReadCoreAsync(path, cancellationToken);
            return doc.Subscriptions
                .Select(s => new PushSubscriptionRecord(s.Endpoint, s.P256dh, s.Auth, s.CreatedAtUtc))
                .ToArray();
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task UpsertAsync(
        PlayerId playerId,
        PushSubscriptionRecord subscription,
        CancellationToken cancellationToken = default)
    {
        var path = GetPath(playerId);
        var gate = GetLock(path);
        await gate.WaitAsync(cancellationToken);
        try
        {
            var doc = await ReadCoreAsync(path, cancellationToken);
            doc.Subscriptions.RemoveAll(s => string.Equals(s.Endpoint, subscription.Endpoint, StringComparison.Ordinal));
            doc.Subscriptions.Add(new PushSubscriptionDocument
            {
                Endpoint = subscription.Endpoint,
                P256dh = subscription.P256dh,
                Auth = subscription.Auth,
                CreatedAtUtc = subscription.CreatedAtUtc,
            });
            var bytes = JsonSerializer.SerializeToUtf8Bytes(doc, PersistenceJson.Options);
            await FileSystemGameRepository.AtomicWriteAsync(path, bytes, cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task DeleteByEndpointAsync(
        PlayerId playerId,
        string endpoint,
        CancellationToken cancellationToken = default)
    {
        var path = GetPath(playerId);
        var gate = GetLock(path);
        await gate.WaitAsync(cancellationToken);
        try
        {
            var doc = await ReadCoreAsync(path, cancellationToken);
            if (doc.Subscriptions.RemoveAll(s => string.Equals(s.Endpoint, endpoint, StringComparison.Ordinal)) == 0)
            {
                return;
            }

            var bytes = JsonSerializer.SerializeToUtf8Bytes(doc, PersistenceJson.Options);
            await FileSystemGameRepository.AtomicWriteAsync(path, bytes, cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    private string GetPath(PlayerId playerId)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(playerId.Value)));
        return Path.Combine(_pushDir, $"subs-{hash[..24]}.json");
    }

    private SemaphoreSlim GetLock(string path) =>
        _locks.GetOrAdd(path, static _ => new SemaphoreSlim(1, 1));

    private static async Task<PushSubscriptionsDocument> ReadCoreAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return new PushSubscriptionsDocument();
        }

        var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        return JsonSerializer.Deserialize<PushSubscriptionsDocument>(bytes, PersistenceJson.Options)
            ?? new PushSubscriptionsDocument();
    }

    public void Dispose()
    {
        foreach (var gate in _locks.Values)
        {
            gate.Dispose();
        }
    }
}

public sealed class FileSystemPlayerProfileStore : IPlayerProfileStore, IDisposable
{
    private readonly string _filePath;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public FileSystemPlayerProfileStore(string rootPath)
    {
        var dir = Path.Combine(Path.GetFullPath(rootPath), "dictionary");
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, "profiles.json");
    }

    public async Task<IReadOnlyDictionary<PlayerSlot, PlayerCustomization>> GetCustomizationsAsync(
        CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var doc = await ReadCoreAsync(cancellationToken);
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
        finally
        {
            _lock.Release();
        }
    }

    public async Task SetDisplayNameAsync(
        PlayerSlot slot,
        string displayName,
        CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var doc = await ReadCoreAsync(cancellationToken);
            var slotKey = ((int)slot).ToString(System.Globalization.CultureInfo.InvariantCulture);
            doc.DisplayNames[slotKey] = displayName;
            var bytes = JsonSerializer.SerializeToUtf8Bytes(doc, PersistenceJson.Options);
            await FileSystemGameRepository.AtomicWriteAsync(_filePath, bytes, cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task SetColorKeyAsync(
        PlayerSlot slot,
        string colorKey,
        CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var doc = await ReadCoreAsync(cancellationToken);
            var slotKey = ((int)slot).ToString(System.Globalization.CultureInfo.InvariantCulture);
            doc.Colors[slotKey] = colorKey;
            var bytes = JsonSerializer.SerializeToUtf8Bytes(doc, PersistenceJson.Options);
            await FileSystemGameRepository.AtomicWriteAsync(_filePath, bytes, cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<PlayerProfilesDocument> ReadCoreAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_filePath))
        {
            return new PlayerProfilesDocument();
        }

        var bytes = await File.ReadAllBytesAsync(_filePath, cancellationToken);
        return JsonSerializer.Deserialize<PlayerProfilesDocument>(bytes, PersistenceJson.Options)
            ?? new PlayerProfilesDocument();
    }

    public void Dispose() => _lock.Dispose();
}

public sealed class FileSystemGameChatRepository : IGameChatRepository, IDisposable
{
    private readonly string _gamesDir;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    public FileSystemGameChatRepository(string rootPath)
    {
        _gamesDir = Path.Combine(Path.GetFullPath(rootPath), "games");
        Directory.CreateDirectory(_gamesDir);
    }

    public async Task<IReadOnlyList<ChatMessage>> GetMessagesAsync(
        GameId gameId,
        CancellationToken cancellationToken = default)
    {
        var gate = GetLock(gameId.Value);
        await gate.WaitAsync(cancellationToken);
        try
        {
            var doc = await ReadCoreAsync(gameId, cancellationToken);
            return doc.Messages
                .Select(m => new ChatMessage(m.MessageId, gameId, (PlayerSlot)m.SenderSlot, m.Text, m.SentAtUtc))
                .ToArray();
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<ChatMessage> AppendAsync(
        ChatMessage message,
        CancellationToken cancellationToken = default)
    {
        var gate = GetLock(message.GameId.Value);
        await gate.WaitAsync(cancellationToken);
        try
        {
            var doc = await ReadCoreAsync(message.GameId, cancellationToken);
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

            var bytes = JsonSerializer.SerializeToUtf8Bytes(doc, PersistenceJson.Options);
            await FileSystemGameRepository.AtomicWriteAsync(GetPath(message.GameId), bytes, cancellationToken);
            return message;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task DeleteAsync(GameId gameId, CancellationToken cancellationToken = default)
    {
        var path = GetPath(gameId);
        var gate = GetLock(gameId.Value);
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<GameChatDocument> ReadCoreAsync(GameId gameId, CancellationToken cancellationToken)
    {
        var path = GetPath(gameId);
        if (!File.Exists(path))
        {
            return new GameChatDocument();
        }

        var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        return JsonSerializer.Deserialize<GameChatDocument>(bytes, PersistenceJson.Options)
            ?? new GameChatDocument();
    }

    private string GetPath(GameId gameId) => Path.Combine(_gamesDir, $"chat-{gameId.Value}.json");

    private SemaphoreSlim GetLock(string key) =>
        _locks.GetOrAdd(key, static _ => new SemaphoreSlim(1, 1));

    public void Dispose()
    {
        foreach (var gate in _locks.Values)
        {
            gate.Dispose();
        }
    }
}
