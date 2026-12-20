using Microsoft.Extensions.Logging;

namespace Balda.Application;

internal static partial class AppLogs
{
    [LoggerMessage(EventId = 1001, Level = LogLevel.Information, Message = "Created game {GameId} ({BoardSize}x{BoardSize}) with seed word {SeedWord}")]
    public static partial void GameCreated(ILogger logger, string gameId, int boardSize, string seedWord);

    [LoggerMessage(EventId = 1002, Level = LogLevel.Information, Message = "Game {GameId} v{Version}: word {Word} ({Points} pts) committed by slot {Slot}")]
    public static partial void WordCommitted(ILogger logger, string gameId, int version, string word, int points, int slot);

    [LoggerMessage(EventId = 1003, Level = LogLevel.Information, Message = "Game {GameId} v{Version}: word {Word} proposed for spouse approval by slot {Slot}")]
    public static partial void WordProposed(ILogger logger, string gameId, int version, string word, int slot);

    [LoggerMessage(EventId = 1004, Level = LogLevel.Information, Message = "Game {GameId} v{Version}: proposal resolved (approved={Approved}, addToHouseDict={AddToHouse})")]
    public static partial void ProposalResolved(ILogger logger, string gameId, int version, bool approved, bool addToHouse);

    [LoggerMessage(EventId = 1005, Level = LogLevel.Warning, Message = "Game {GameId}: concurrency conflict during save; returning latest state")]
    public static partial void ConcurrencyConflict(ILogger logger, string gameId);

    [LoggerMessage(EventId = 1006, Level = LogLevel.Information, Message = "Game {GameId} deleted by slot {Slot} without score impact")]
    public static partial void GameDeleted(ILogger logger, string gameId, int slot);

    [LoggerMessage(EventId = 1007, Level = LogLevel.Information, Message = "Game {GameId}: chat message sent by slot {Slot} ({Length} chars)")]
    public static partial void ChatMessageSent(ILogger logger, string gameId, int slot, int length);
}
