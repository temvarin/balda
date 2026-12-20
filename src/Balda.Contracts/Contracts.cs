namespace Balda.Contracts;

public static class BaldaConstants
{
    public const int CurrentSchemaVersion = 1;
    public const string CsrfHeaderName = "X-Balda-Client";
    public const string CsrfHeaderValue = "1";
    public const string GameHubPath = "/hubs/game";
}

/// <summary>
/// Typed SignalR client contract pushed from Balda.Server to Balda.Client.
/// </summary>
public interface IGameClient
{
    Task OnGameUpdated(GameSnapshotDto snapshot);
    Task OnGameDeleted(string gameId);
    Task OnProfilesUpdated();
    Task OnChatMessageReceived(ChatMessageDto message);
}

public sealed record CurrentUserDto(
    string Id,
    string DisplayName,
    int Slot,
    string ColorKey,
    string OpponentDisplayName,
    string OpponentColorKey,
    bool IsDevelopmentAuth);

public sealed record PlayerDto(
    string Id,
    string DisplayName,
    int Slot,
    int Score,
    string ColorKey);

public sealed record CellCoordDto(int Row, int Col);

public sealed record PlayedWordDto(
    int TurnNumber,
    int PlayedBySlot,
    string Word,
    int Points,
    CellCoordDto Placement,
    string Letter,
    IReadOnlyList<CellCoordDto> Path,
    bool WasApprovedManually,
    DateTimeOffset PlayedAtUtc);

public sealed record PendingProposalDto(
    int ProposedBySlot,
    string ProposerDisplayName,
    string Word,
    int Points,
    CellCoordDto Placement,
    string Letter,
    IReadOnlyList<CellCoordDto> Path,
    DateTimeOffset ProposedAtUtc);

public sealed record GameSnapshotDto(
    int SchemaVersion,
    string GameId,
    int BoardSize,
    string SeedWord,
    string Status,
    int Version,
    int ConsecutivePasses,
    string FlatBoard,
    PlayerDto Player1,
    PlayerDto Player2,
    int ActiveSlot,
    int ViewerSlot,
    bool IsMyTurn,
    bool CanResolveProposal,
    IReadOnlyList<PlayedWordDto> PlayedWords,
    PendingProposalDto? PendingProposal,
    int? WinnerSlot,
    bool EndedByResignation,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

public sealed record GameSummaryDto(
    string GameId,
    int BoardSize,
    string SeedWord,
    string Status,
    int Version,
    PlayerDto Player1,
    PlayerDto Player2,
    int ActiveSlot,
    int ViewerSlot,
    bool IsMyTurn,
    bool NeedsMyApproval,
    string? PendingProposalWord,
    int? WinnerSlot,
    string PreviewFlatBoard,
    DateTimeOffset UpdatedAtUtc);

public sealed record LobbyDto(
    CurrentUserDto CurrentUser,
    IReadOnlyList<GameSummaryDto> ActiveGames,
    IReadOnlyList<GameSummaryDto> CompletedGames,
    int BuiltInDictionaryCount,
    int HouseDictionaryCount);

public sealed record HouseDictionaryDto(IReadOnlyList<string> Words);

public sealed record ChatMessageDto(
    Guid MessageId,
    string GameId,
    int SenderSlot,
    string SenderDisplayName,
    string SenderColorKey,
    string Text,
    DateTimeOffset SentAtUtc);

public sealed record GameChatDto(
    string GameId,
    IReadOnlyList<ChatMessageDto> Messages);

public sealed record SendChatMessageRequest(Guid MessageId, string Text);

public sealed record WordSenseDto(string Text, string? StyleLabel);

public sealed record WordHomonymDto(
    string? Numeral,
    string GrammarLabel,
    IReadOnlyList<WordSenseDto> Senses);

public sealed record WordDefinitionDto(
    string Word,
    string DisplayHeadword,
    string SourceName,
    IReadOnlyList<WordHomonymDto> Homonyms);

public sealed record WordDefinitionLookupDto(
    string Word,
    bool Found,
    WordDefinitionDto? Definition,
    bool IsInHouseDictionary);

public sealed record CreateGameRequest(int BoardSize);

public sealed record UpdateDisplayNameRequest(string DisplayName);

public sealed record UpdatePlayerColorRequest(string ColorKey);

public sealed record SubmitMoveRequest(
    Guid CommandId,
    int ExpectedVersion,
    CellCoordDto Placement,
    string Letter,
    IReadOnlyList<CellCoordDto> Path,
    bool AllowProposal = false);

public sealed record ResolveProposalRequest(
    Guid CommandId,
    int ExpectedVersion,
    bool Approve,
    bool AddToHouseDictionary);

public sealed record PassTurnRequest(Guid CommandId, int ExpectedVersion);

public sealed record ResignGameRequest(Guid CommandId, int ExpectedVersion);

public sealed record PushPublicKeyDto(bool Enabled, string? PublicKey);

public sealed record PushSubscriptionRequest(string Endpoint, string P256dh, string Auth);

public sealed record UnsubscribePushRequest(string Endpoint);

public sealed record ApiErrorDto(
    string Code,
    string Message,
    GameSnapshotDto? LatestSnapshot = null);
