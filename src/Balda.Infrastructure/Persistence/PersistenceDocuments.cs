using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Balda.Domain.Model;
using Balda.Domain.Ports;

namespace Balda.Infrastructure.Persistence;

internal static class PersistenceJson
{
    public const int CurrentSchemaVersion = 1;

    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

internal sealed class GameDocument
{
    public int SchemaVersion { get; set; } = PersistenceJson.CurrentSchemaVersion;
    public required string Id { get; set; }
    public int BoardSize { get; set; }
    public required string SeedWord { get; set; }
    public required string FlatBoard { get; set; }
    public required PlayerDocument Player1 { get; set; }
    public required PlayerDocument Player2 { get; set; }
    public int ActiveSlot { get; set; }
    public int Status { get; set; }
    public int Version { get; set; }
    public int ConsecutivePasses { get; set; }
    public List<PlayedWordDocument> PlayedWords { get; set; } = [];
    public PendingProposalDocument? PendingProposal { get; set; }
    public int? WinnerSlot { get; set; }
    public bool EndedByResignation { get; set; }
    public Guid? LastProcessedCommandId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

internal sealed class PlayerDocument
{
    public required string Id { get; set; }
    public required string DisplayName { get; set; }
    public int Slot { get; set; }
}

internal sealed class CoordDocument
{
    public int Row { get; set; }
    public int Col { get; set; }
}

internal sealed class PlayedWordDocument
{
    public int TurnNumber { get; set; }
    public int PlayedBy { get; set; }
    public required string Word { get; set; }
    public int Points { get; set; }
    public required CoordDocument Placement { get; set; }
    public required string Letter { get; set; }
    public List<CoordDocument> Path { get; set; } = [];
    public bool WasApprovedManually { get; set; }
    public DateTimeOffset PlayedAtUtc { get; set; }
}

internal sealed class PendingProposalDocument
{
    public int ProposedBy { get; set; }
    public required string Word { get; set; }
    public int Points { get; set; }
    public required CoordDocument Placement { get; set; }
    public required string Letter { get; set; }
    public List<CoordDocument> Path { get; set; } = [];
    public DateTimeOffset ProposedAtUtc { get; set; }
}

internal sealed class GameIndexDocument
{
    public int SchemaVersion { get; set; } = PersistenceJson.CurrentSchemaVersion;
    public Dictionary<string, GameSummaryDocument> Items { get; set; } = new(StringComparer.Ordinal);
}

internal sealed class GameSummaryDocument
{
    public required string Id { get; set; }
    public int BoardSize { get; set; }
    public required string SeedWord { get; set; }
    public int Status { get; set; }
    public int Version { get; set; }
    public required PlayerDocument Player1 { get; set; }
    public required PlayerDocument Player2 { get; set; }
    public int Player1Score { get; set; }
    public int Player2Score { get; set; }
    public int ActiveSlot { get; set; }
    public int? PendingProposalBy { get; set; }
    public string? PendingProposalWord { get; set; }
    public int? WinnerSlot { get; set; }
    public required string PreviewFlatBoard { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

internal sealed class HouseDictionaryDocument
{
    public int SchemaVersion { get; set; } = PersistenceJson.CurrentSchemaVersion;
    public List<string> Words { get; set; } = [];
}

internal sealed class GameChatDocument
{
    public int SchemaVersion { get; set; } = PersistenceJson.CurrentSchemaVersion;
    public List<ChatMessageDocument> Messages { get; set; } = [];
}

internal sealed class ChatMessageDocument
{
    public Guid MessageId { get; set; }
    public int SenderSlot { get; set; }
    public required string Text { get; set; }
    public DateTimeOffset SentAtUtc { get; set; }
}

internal sealed class PlayerProfilesDocument
{
    public int SchemaVersion { get; set; } = PersistenceJson.CurrentSchemaVersion;
    public Dictionary<string, string> DisplayNames { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Colors { get; set; } = new(StringComparer.Ordinal);
}

internal sealed class PushSubscriptionsDocument
{
    public int SchemaVersion { get; set; } = PersistenceJson.CurrentSchemaVersion;
    public List<PushSubscriptionDocument> Subscriptions { get; set; } = [];
}

internal sealed class PushSubscriptionDocument
{
    public required string Endpoint { get; set; }
    public required string P256dh { get; set; }
    public required string Auth { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}

internal static class PersistenceMapper
{
    public static GameDocument ToDocument(Game game) => new()
    {
        SchemaVersion = PersistenceJson.CurrentSchemaVersion,
        Id = game.Id.Value,
        BoardSize = (int)game.BoardSize,
        SeedWord = game.SeedWord,
        FlatBoard = game.Board.ToFlatString(),
        Player1 = ToPlayerDoc(game.Player1),
        Player2 = ToPlayerDoc(game.Player2),
        ActiveSlot = (int)game.ActiveSlot,
        Status = (int)game.Status,
        Version = game.Version,
        ConsecutivePasses = game.ConsecutivePasses,
        PlayedWords = game.PlayedWords.Select(w => new PlayedWordDocument
        {
            TurnNumber = w.TurnNumber,
            PlayedBy = (int)w.PlayedBy,
            Word = w.Word,
            Points = w.Points,
            Placement = new CoordDocument { Row = w.Placement.Row, Col = w.Placement.Col },
            Letter = w.Letter.ToString(),
            Path = w.Path.Select(c => new CoordDocument { Row = c.Row, Col = c.Col }).ToList(),
            WasApprovedManually = w.WasApprovedManually,
            PlayedAtUtc = w.PlayedAtUtc,
        }).ToList(),
        PendingProposal = game.PendingProposal is null
            ? null
            : new PendingProposalDocument
            {
                ProposedBy = (int)game.PendingProposal.ProposedBy,
                Word = game.PendingProposal.Word,
                Points = game.PendingProposal.Points,
                Placement = new CoordDocument
                {
                    Row = game.PendingProposal.Placement.Row,
                    Col = game.PendingProposal.Placement.Col,
                },
                Letter = game.PendingProposal.Letter.ToString(),
                Path = game.PendingProposal.Path.Select(c => new CoordDocument { Row = c.Row, Col = c.Col }).ToList(),
                ProposedAtUtc = game.PendingProposal.ProposedAtUtc,
            },
        WinnerSlot = game.WinnerSlot.HasValue ? (int)game.WinnerSlot.Value : null,
        EndedByResignation = game.EndedByResignation,
        LastProcessedCommandId = game.LastProcessedCommandId,
        CreatedAtUtc = game.CreatedAtUtc,
        UpdatedAtUtc = game.UpdatedAtUtc,
    };

    public static Game FromDocument(GameDocument doc)
    {
        var boardSize = (BoardSize)doc.BoardSize;
        var board = Board.FromFlatString(boardSize, doc.FlatBoard);
        var p1 = FromPlayerDoc(doc.Player1);
        var p2 = FromPlayerDoc(doc.Player2);

        var playedWords = doc.PlayedWords.Select(w => new PlayedWord(
            w.TurnNumber,
            (PlayerSlot)w.PlayedBy,
            w.Word,
            w.Points,
            new CellCoord(w.Placement.Row, w.Placement.Col),
            w.Letter[0],
            w.Path.Select(c => new CellCoord(c.Row, c.Col)).ToImmutableArray(),
            w.WasApprovedManually,
            w.PlayedAtUtc)).ToImmutableArray();

        PendingProposal? proposal = doc.PendingProposal is null
            ? null
            : new PendingProposal(
                (PlayerSlot)doc.PendingProposal.ProposedBy,
                doc.PendingProposal.Word,
                doc.PendingProposal.Points,
                new CellCoord(doc.PendingProposal.Placement.Row, doc.PendingProposal.Placement.Col),
                doc.PendingProposal.Letter[0],
                doc.PendingProposal.Path.Select(c => new CellCoord(c.Row, c.Col)).ToImmutableArray(),
                doc.PendingProposal.ProposedAtUtc);

        return Game.Rehydrate(
            new GameId(doc.Id),
            boardSize,
            doc.SeedWord,
            board,
            p1,
            p2,
            (PlayerSlot)doc.ActiveSlot,
            (GameStatus)doc.Status,
            doc.Version,
            doc.ConsecutivePasses,
            playedWords,
            proposal,
            doc.WinnerSlot.HasValue ? (PlayerSlot)doc.WinnerSlot.Value : null,
            doc.EndedByResignation,
            doc.LastProcessedCommandId,
            doc.CreatedAtUtc,
            doc.UpdatedAtUtc);
    }

    public static GameSummaryDocument ToSummaryDocument(Game game) => new()
    {
        Id = game.Id.Value,
        BoardSize = (int)game.BoardSize,
        SeedWord = game.SeedWord,
        Status = (int)game.Status,
        Version = game.Version,
        Player1 = ToPlayerDoc(game.Player1),
        Player2 = ToPlayerDoc(game.Player2),
        Player1Score = game.Player1Score,
        Player2Score = game.Player2Score,
        ActiveSlot = (int)game.ActiveSlot,
        PendingProposalBy = game.PendingProposal is null ? null : (int)game.PendingProposal.ProposedBy,
        PendingProposalWord = game.PendingProposal?.Word,
        WinnerSlot = game.WinnerSlot.HasValue ? (int)game.WinnerSlot.Value : null,
        PreviewFlatBoard = game.Board.ToFlatString(),
        UpdatedAtUtc = game.UpdatedAtUtc,
    };

    public static GameSummary FromSummaryDocument(GameSummaryDocument doc) => new(
        new GameId(doc.Id),
        (BoardSize)doc.BoardSize,
        doc.SeedWord,
        (GameStatus)doc.Status,
        doc.Version,
        FromPlayerDoc(doc.Player1),
        FromPlayerDoc(doc.Player2),
        doc.Player1Score,
        doc.Player2Score,
        (PlayerSlot)doc.ActiveSlot,
        doc.PendingProposalBy.HasValue ? (PlayerSlot)doc.PendingProposalBy.Value : null,
        doc.PendingProposalWord,
        doc.WinnerSlot.HasValue ? (PlayerSlot)doc.WinnerSlot.Value : null,
        doc.PreviewFlatBoard,
        doc.UpdatedAtUtc);

    private static PlayerDocument ToPlayerDoc(PlayerProfile profile) => new()
    {
        Id = profile.Id.Value,
        DisplayName = profile.DisplayName,
        Slot = (int)profile.Slot,
    };

    private static PlayerProfile FromPlayerDoc(PlayerDocument doc) =>
        new(new PlayerId(doc.Id), doc.DisplayName, (PlayerSlot)doc.Slot);
}
