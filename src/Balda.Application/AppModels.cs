using Balda.Domain.Model;
using Balda.Domain.Ports;

namespace Balda.Application;

public enum FailureKind
{
    Validation = 1,
    NotFound = 2,
    Forbidden = 3,
    Conflict = 4,
}

public sealed record AppError(
    FailureKind Kind,
    string Code,
    string Message,
    Game? LatestGame = null)
{
    public static AppError FromDomain(DomainError error)
    {
        var kind = error.Code switch
        {
            "game_not_found" => FailureKind.NotFound,
            "forbidden_player" or "cannot_resolve_own_proposal" => FailureKind.Forbidden,
            "version_conflict" or "proposal_pending" or "not_your_turn" or "game_not_active" => FailureKind.Conflict,
            _ => FailureKind.Validation,
        };

        return new AppError(kind, error.Code, error.Message);
    }

    public static AppError ConflictWithLatest(Game latest) =>
        new(
            FailureKind.Conflict,
            "version_conflict",
            "Партия уже обновилась на другом устройстве. Состояние синхронизировано.",
            latest);
}

public sealed class AppResult<T>
{
    private AppResult(T? value, AppError? error)
    {
        Value = value;
        Error = error;
    }

    public bool IsSuccess => Error is null;
    public T? Value { get; }
    public AppError? Error { get; }

    public static AppResult<T> Success(T value) => new(value, null);
    public static AppResult<T> Failure(AppError error) => new(default, error);
}

public sealed record LobbyView(
    PlayerProfile CurrentPlayer,
    PlayerProfile Opponent,
    IReadOnlyList<GameSummary> ActiveGames,
    IReadOnlyList<GameSummary> CompletedGames,
    int BuiltInDictionaryCount,
    int HouseDictionaryCount);

public sealed record SubmitMoveInput(
    GameId GameId,
    PlayerId ActorId,
    Guid CommandId,
    int ExpectedVersion,
    CellCoord Placement,
    string Letter,
    IReadOnlyList<CellCoord> Path,
    bool AllowProposal = false);

public sealed record ResolveProposalInput(
    GameId GameId,
    PlayerId ActorId,
    Guid CommandId,
    int ExpectedVersion,
    bool Approve,
    bool AddToHouseDictionary);

public sealed record GameActionInput(
    GameId GameId,
    PlayerId ActorId,
    Guid CommandId,
    int ExpectedVersion);
