using Balda.Application.Handlers;
using Balda.Contracts;
using Balda.Domain.Model;
using Balda.Domain.Ports;
using Balda.Domain.Rules;

namespace Balda.Server.Mapping;

public static class ContractMapper
{
    public static GameSnapshotDto ToSnapshotDto(
        Game game,
        PlayerSlot viewerSlot,
        IReadOnlyDictionary<PlayerSlot, PlayerCustomization>? customizations = null)
    {
        var p1Name = ResolveName(game.Player1, customizations);
        var p2Name = ResolveName(game.Player2, customizations);
        var p1Color = ResolveColor(game.Player1.Slot, customizations);
        var p2Color = ResolveColor(game.Player2.Slot, customizations);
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
            new PlayerDto(game.Player1.Id.Value, p1Name, 1, game.Player1Score, p1Color),
            new PlayerDto(game.Player2.Id.Value, p2Name, 2, game.Player2Score, p2Color),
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
        IReadOnlyDictionary<PlayerSlot, PlayerCustomization>? customizations = null) => new(
        summary.Id.Value,
        (int)summary.BoardSize,
        summary.SeedWord,
        summary.Status.ToString(),
        summary.Version,
        new PlayerDto(
            summary.Player1.Id.Value,
            ResolveName(summary.Player1, customizations),
            1,
            summary.Player1Score,
            ResolveColor(summary.Player1.Slot, customizations)),
        new PlayerDto(
            summary.Player2.Id.Value,
            ResolveName(summary.Player2, customizations),
            2,
            summary.Player2Score,
            ResolveColor(summary.Player2.Slot, customizations)),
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

    public static string ResolveName(PlayerProfile profile, IReadOnlyDictionary<PlayerSlot, PlayerCustomization>? customizations) =>
        customizations is not null
        && customizations.TryGetValue(profile.Slot, out var custom)
        && !string.IsNullOrWhiteSpace(custom.DisplayName)
            ? custom.DisplayName
            : profile.DisplayName;

    public static string ResolveColor(PlayerSlot slot, IReadOnlyDictionary<PlayerSlot, PlayerCustomization>? customizations) =>
        customizations is not null && customizations.TryGetValue(slot, out var custom)
            ? PlayerColors.NormalizeOrDefault(custom.ColorKey, slot)
            : PlayerColors.DefaultForSlot(slot);

    public static ChatMessageDto ToChatMessageDto(
        ChatMessage message,
        IUserDirectory users,
        IReadOnlyDictionary<PlayerSlot, PlayerCustomization>? customizations = null)
    {
        var sender = users.GetPlayerBySlot(message.SenderSlot);
        return new ChatMessageDto(
            message.MessageId,
            message.GameId.Value,
            (int)message.SenderSlot,
            ResolveName(sender, customizations),
            ResolveColor(message.SenderSlot, customizations),
            message.Text,
            message.SentAtUtc);
    }

    public static WordDefinitionLookupDto ToWordDefinitionLookupDto(WordDefinitionLookupResult result)
    {
        WordDefinitionDto? defDto = result.Definition is null
            ? null
            : new WordDefinitionDto(
                result.Definition.NormalizedWord,
                result.Definition.DisplayHeadword,
                result.Definition.SourceName,
                result.Definition.Homonyms
                    .Select(h => new WordHomonymDto(
                        h.Numeral,
                        h.GrammarLabel,
                        h.Senses.Select(s => new WordSenseDto(s.Text, s.StyleLabel)).ToArray()))
                    .ToArray());

        return new WordDefinitionLookupDto(
            result.NormalizedWord,
            result.Definition is not null,
            defDto,
            result.IsInHouseDictionary);
    }
}
