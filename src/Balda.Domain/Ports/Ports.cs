using Balda.Domain.Model;

namespace Balda.Domain.Ports;

public sealed record StoredDocument<T>(T Value, string ETag);

public sealed record GameSummary(
    GameId Id,
    BoardSize BoardSize,
    string SeedWord,
    GameStatus Status,
    int Version,
    PlayerProfile Player1,
    PlayerProfile Player2,
    int Player1Score,
    int Player2Score,
    PlayerSlot ActiveSlot,
    PlayerSlot? PendingProposalBy,
    string? PendingProposalWord,
    PlayerSlot? WinnerSlot,
    string PreviewFlatBoard,
    DateTimeOffset UpdatedAtUtc);

public sealed record PushSubscriptionRecord(
    string Endpoint,
    string P256dh,
    string Auth,
    DateTimeOffset CreatedAtUtc);

public sealed class ConcurrencyConflictException : Exception
{
    public ConcurrencyConflictException()
        : base("Optimistic concurrency precondition failed.")
    {
    }

    public ConcurrencyConflictException(string message)
        : base(message)
    {
    }

    public ConcurrencyConflictException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public interface IWordDictionary
{
    int WordCount { get; }
    bool Contains(string normalizedWord);
    string PickSeedWord(BoardSize size, IReadOnlySet<string> recentlyUsedSeeds);
}

public interface IWordDefinitionProvider
{
    string SourceName { get; }
    ValueTask<WordDefinition?> GetDefinitionAsync(string normalizedWord, CancellationToken cancellationToken = default);
}

public interface IHouseDictionaryStore
{
    Task<IReadOnlyList<string>> GetWordsAsync(CancellationToken cancellationToken = default);
    Task<bool> ContainsAsync(string normalizedWord, CancellationToken cancellationToken = default);
    Task AddWordAsync(string normalizedWord, CancellationToken cancellationToken = default);
    Task RemoveWordAsync(string normalizedWord, CancellationToken cancellationToken = default);
}

public interface IGameRepository
{
    Task<StoredDocument<Game>?> GetAsync(GameId id, CancellationToken cancellationToken = default);
    Task<string> CreateAsync(Game game, CancellationToken cancellationToken = default);
    Task<string> SaveAsync(Game game, string expectedETag, CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(GameId id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GameSummary>> ListSummariesAsync(CancellationToken cancellationToken = default);
}

public interface IGameChatRepository
{
    Task<IReadOnlyList<ChatMessage>> GetMessagesAsync(GameId gameId, CancellationToken cancellationToken = default);
    Task<ChatMessage> AppendAsync(ChatMessage message, CancellationToken cancellationToken = default);
    Task DeleteAsync(GameId gameId, CancellationToken cancellationToken = default);
}

public interface IGameNotifier
{
    Task NotifyGameUpdatedAsync(Game game, CancellationToken cancellationToken = default);
    Task NotifyGameDeletedAsync(GameId gameId, PlayerId player1Id, PlayerId player2Id, CancellationToken cancellationToken = default);
    Task NotifyProfilesUpdatedAsync(PlayerId player1Id, PlayerId player2Id, CancellationToken cancellationToken = default);
    Task NotifyChatMessageAsync(GameId gameId, PlayerId player1Id, PlayerId player2Id, ChatMessage message, CancellationToken cancellationToken = default);
}

public interface IPushSubscriptionStore
{
    Task<IReadOnlyList<PushSubscriptionRecord>> GetForPlayerAsync(
        PlayerId playerId,
        CancellationToken cancellationToken = default);

    Task UpsertAsync(
        PlayerId playerId,
        PushSubscriptionRecord subscription,
        CancellationToken cancellationToken = default);

    Task DeleteByEndpointAsync(
        PlayerId playerId,
        string endpoint,
        CancellationToken cancellationToken = default);
}

public interface IPushNotificationService
{
    string? GetVapidPublicKey();

    Task NotifyTurnAsync(
        PlayerId recipient,
        GameId gameId,
        string body,
        CancellationToken cancellationToken = default);

    Task NotifyProposalAsync(
        PlayerId recipient,
        GameId gameId,
        string proposerName,
        string word,
        CancellationToken cancellationToken = default);
}

public interface IUserDirectory
{
    PlayerProfile? TryGetPlayer(PlayerId playerId);
    IReadOnlyList<PlayerProfile> GetAllPlayers();
    PlayerProfile GetPlayerBySlot(PlayerSlot slot);
    PlayerProfile GetOpponent(PlayerSlot slot);
}

public sealed record PlayerCustomization(string? DisplayName, string? ColorKey);

public interface IPlayerProfileStore
{
    Task<IReadOnlyDictionary<PlayerSlot, PlayerCustomization>> GetCustomizationsAsync(CancellationToken cancellationToken = default);
    Task SetDisplayNameAsync(PlayerSlot slot, string displayName, CancellationToken cancellationToken = default);
    Task SetColorKeyAsync(PlayerSlot slot, string colorKey, CancellationToken cancellationToken = default);
}
