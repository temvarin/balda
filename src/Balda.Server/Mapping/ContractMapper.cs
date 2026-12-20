using Balda.Contracts;
using Balda.Domain.Model;
using Balda.Domain.Ports;

namespace Balda.Server.Mapping;

public static class ContractMapper
{
    public static GameSnapshotDto ToSnapshotDto(
        Game game,
        PlayerSlot viewerSlot,
        IReadOnlyDictionary<PlayerSlot, string>? nameOverrides = null)
    {
        var p1Name = ResolveName(game.Player1, nameOverrides);
        var p2Name = ResolveName(game.Player2, nameOverrides);
        var pending = game.PendingProposal;
        PendingProposalDto? pendingDto = pending is null
            ? null
            : new PendingProposalDto(
                (int)pending.ProposedBy,
                pending.ProposedBy == PlayerSlot.Player1 ? p1Name : p2Name,
                pending.Word,
                pending.Points,
                new CellCoordDto(pending.Placement.Row, pending.Placement.Col),
                pending.Letter.ToString(),
                pending.Path.Select(c => new CellCoordDto(c.Row, c.Col)).ToArray(),
                pending.ProposedAtUtc);

        var playedWords = game.PlayedWords
            .Select(w => new PlayedWordDto(
                w.TurnNumber,
                (int)w.PlayedBy,
                w.Word,
                w.Points,
                new CellCoordDto(w.Placement.Row, w.Placement.Col),
                w.Letter.ToString(),
                w.Path.Select(c => new CellCoordDto(c.Row, c.Col)).ToArray(),
                w.WasApprovedManually,
                w.PlayedAtUtc))
            .ToArray();

        return new GameSnapshotDto(
            BaldaConstants.CurrentSchemaVersion,
            game.Id.Value,
            (int)game.BoardSize,
            game.SeedWord,
            game.Status.ToString(),
            game.Version,
            game.ConsecutivePasses,
            game.Board.ToFlatString(),
            new PlayerDto(game.Player1.Id.Value, p1Name, 1, game.Player1Score),
            new PlayerDto(game.Player2.Id.Value, p2Name, 2, game.Player2Score),
            (int)game.ActiveSlot,
            (int)viewerSlot,
            IsMyTurn: game.Status == GameStatus.Active && game.ActiveSlot == viewerSlot,
            CanResolveProposal: game.Status == GameStatus.AwaitingApproval
                && pending is not null
                && pending.ProposedBy != viewerSlot,
            playedWords,
            pendingDto,
            game.WinnerSlot.HasValue ? (int)game.WinnerSlot.Value : null,
            game.EndedByResignation,
            game.CreatedAtUtc,
            game.UpdatedAtUtc);
    }

    public static GameSummaryDto ToSummaryDto(
        GameSummary summary,
        PlayerSlot viewerSlot,
        IReadOnlyDictionary<PlayerSlot, string>? nameOverrides = null) => new(
        summary.Id.Value,
        (int)summary.BoardSize,
        summary.SeedWord,
        summary.Status.ToString(),
        summary.Version,
        new PlayerDto(summary.Player1.Id.Value, ResolveName(summary.Player1, nameOverrides), 1, summary.Player1Score),
        new PlayerDto(summary.Player2.Id.Value, ResolveName(summary.Player2, nameOverrides), 2, summary.Player2Score),
        (int)summary.ActiveSlot,
        (int)viewerSlot,
        IsMyTurn: summary.Status == GameStatus.Active && summary.ActiveSlot == viewerSlot,
        NeedsMyApproval: summary.Status == GameStatus.AwaitingApproval
            && summary.PendingProposalBy.HasValue
            && summary.PendingProposalBy.Value != viewerSlot,
        summary.PendingProposalWord,
        summary.WinnerSlot.HasValue ? (int)summary.WinnerSlot.Value : null,
        summary.PreviewFlatBoard,
        summary.UpdatedAtUtc);

    private static string ResolveName(PlayerProfile profile, IReadOnlyDictionary<PlayerSlot, string>? overrides) =>
        overrides is not null && overrides.TryGetValue(profile.Slot, out var custom)
            ? custom
            : profile.DisplayName;
}
