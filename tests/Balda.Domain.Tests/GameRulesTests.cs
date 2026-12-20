using Balda.Domain.Model;
using Balda.Domain.Rules;
using Xunit;

namespace Balda.Domain.Tests;

public sealed class GameRulesTests
{
    private static readonly PlayerProfile P1 = new(new PlayerId("p1"), "Артём", PlayerSlot.Player1);
    private static readonly PlayerProfile P2 = new(new PlayerId("p2"), "Жена", PlayerSlot.Player2);
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    private static Game Create5x5(string seed = "БАЛДА") =>
        Game.Start(GameId.NewId(), BoardSize.FiveByFive, seed, P1, P2, PlayerSlot.Player1, Now).Value!;

    [Theory]
    [InlineData("ёж", "ЕЖ")]
    [InlineData("Ёлка", "ЕЛКА")]
    [InlineData("  ножницы ", "НОЖНИЦЫ")]
    public void RussianAlphabet_NormalizesYoToYeAndUppercase(string input, string expected)
    {
        Assert.True(RussianAlphabet.TryNormalizeWord(input, out var normalized));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("hello")]
    [InlineData("ба-лда")]
    [InlineData("дом1")]
    [InlineData("")]
    public void RussianAlphabet_RejectsInvalidInput(string input)
    {
        Assert.False(RussianAlphabet.TryNormalizeWord(input, out _));
    }

    [Fact]
    public void SubmitMove_ValidDictionaryWord_CommitsAndFlipsTurn()
    {
        var game = Create5x5("БАЛДА");
        // Row 2 has Б(2,0) А(2,1) Л(2,2) Д(2,3) А(2,4). Place К at (1,2) -> К(1,2) Л(2,2) А(2,1)? No: let's place О at (1,2) -> О(1,2) Л(2,2) Д(2,3) -> wait use Л(2,2) А(2,1) Б(2,0) = ЛАБ, better: place С at (1,2) -> Л(2,2) А(2,1) С(1,1)? Keep orthogonal: place Л at (1,0) -> Л(1,0) Б(2,0) А(2,1)
        // Even cleaner: place Б at (1,1) -> БАЛ: Б(1,1) А(2,1) Л(2,2)
        var result = game.SubmitMove(
            P1.Id,
            placement: new CellCoord(1, 1),
            rawLetter: "б",
            rawPath: [new CellCoord(1, 1), new CellCoord(2, 1), new CellCoord(2, 2)],
            isKnownWord: true,
            commandId: Guid.NewGuid(),
            Now);

        Assert.True(result.IsSuccess);
        var next = result.Value!;
        Assert.Equal(2, next.Version);
        Assert.Equal(GameStatus.Active, next.Status);
        Assert.Equal(PlayerSlot.Player2, next.ActiveSlot);
        Assert.Equal(3, next.Player1Score);
        Assert.Equal('Б', next.Board.GetCell(new CellCoord(1, 1)));
        Assert.Single(next.PlayedWords);
    }

    [Fact]
    public void SubmitMove_DiagonalPath_IsRejected()
    {
        var game = Create5x5("БАЛДА");
        var result = game.SubmitMove(
            P1.Id,
            new CellCoord(1, 1),
            "О",
            [new CellCoord(1, 1), new CellCoord(2, 2)], // diagonal!
            isKnownWord: true,
            Guid.NewGuid(),
            Now);

        Assert.False(result.IsSuccess);
        Assert.Equal("path_not_orthogonal", result.Error!.Code);
    }

    [Fact]
    public void SubmitMove_MissingNewLetterInPath_IsRejected()
    {
        var game = Create5x5("БАЛДА");
        var result = game.SubmitMove(
            P1.Id,
            new CellCoord(1, 1),
            "О",
            [new CellCoord(2, 0), new CellCoord(2, 1), new CellCoord(2, 2)],
            isKnownWord: true,
            Guid.NewGuid(),
            Now);

        Assert.False(result.IsSuccess);
        Assert.Equal("path_missing_new_letter", result.Error!.Code);
    }

    [Fact]
    public void SubmitMove_UnknownWord_WhenProposalNotAllowed_ReturnsWordNotInDictionary()
    {
        var game = Create5x5("БАЛДА");
        var rejected = game.SubmitMove(
            P1.Id,
            new CellCoord(1, 1),
            "Ъ",
            [new CellCoord(1, 1), new CellCoord(2, 1)],
            isKnownWord: false,
            Guid.NewGuid(),
            Now,
            allowProposal: false);

        Assert.False(rejected.IsSuccess);
        Assert.Equal("word_not_in_dictionary", rejected.Error!.Code);

        var proposed = game.SubmitMove(
            P1.Id,
            new CellCoord(1, 1),
            "Ъ",
            [new CellCoord(1, 1), new CellCoord(2, 1)],
            isKnownWord: false,
            Guid.NewGuid(),
            Now,
            allowProposal: true);

        Assert.True(proposed.IsSuccess);
        Assert.Equal(GameStatus.AwaitingApproval, proposed.Value!.Status);
    }

    [Fact]
    public void SubmitMove_NonAdjacentPlacement_IsRejected()
    {
        var game = Create5x5("БАЛДА");
        var result = game.SubmitMove(
            P1.Id,
            new CellCoord(0, 0),
            "К",
            [new CellCoord(0, 0), new CellCoord(0, 1)],
            isKnownWord: true,
            Guid.NewGuid(),
            Now);

        Assert.False(result.IsSuccess);
        Assert.Equal("cell_not_adjacent", result.Error!.Code);
    }

    [Fact]
    public void SubmitMove_DuplicateWordOrSeedWord_IsRejected()
    {
        var game = Create5x5("БАЛДА");
        var afterFirst = game.SubmitMove(
            P1.Id,
            new CellCoord(1, 1),
            "Б",
            [new CellCoord(1, 1), new CellCoord(2, 1), new CellCoord(2, 2)],
            isKnownWord: true,
            Guid.NewGuid(),
            Now).Value!;

        var duplicate = afterFirst.SubmitMove(
            P2.Id,
            new CellCoord(3, 1),
            "Б",
            [new CellCoord(3, 1), new CellCoord(2, 1), new CellCoord(2, 2)],
            isKnownWord: true,
            Guid.NewGuid(),
            Now);

        Assert.False(duplicate.IsSuccess);
        Assert.Equal("word_already_used", duplicate.Error!.Code);
    }

    [Fact]
    public void SubmitMove_SameCommandId_IsIdempotent()
    {
        var game = Create5x5("БАЛДА");
        var commandId = Guid.NewGuid();

        var first = game.SubmitMove(
            P1.Id,
            new CellCoord(1, 1),
            "Б",
            [new CellCoord(1, 1), new CellCoord(2, 1), new CellCoord(2, 2)],
            isKnownWord: true,
            commandId,
            Now).Value!;

        var replay = first.SubmitMove(
            P1.Id,
            new CellCoord(1, 1),
            "Б",
            [new CellCoord(1, 1), new CellCoord(2, 1), new CellCoord(2, 2)],
            isKnownWord: true,
            commandId,
            Now);

        Assert.True(replay.IsSuccess);
        Assert.Equal(first.Version, replay.Value!.Version);
        Assert.Equal(3, replay.Value.Player1Score);
    }

    [Fact]
    public void UnknownWordProposal_ApproveAndRejectWorkflows()
    {
        var game = Create5x5("БАЛДА");
        var proposed = game.SubmitMove(
            P1.Id,
            new CellCoord(1, 1),
            "О",
            [new CellCoord(1, 1), new CellCoord(2, 1), new CellCoord(2, 2)], // ОАЛ (unknown)
            isKnownWord: false,
            Guid.NewGuid(),
            Now).Value!;

        Assert.Equal(GameStatus.AwaitingApproval, proposed.Status);
        Assert.Equal(Board.EmptyCell, proposed.Board.GetCell(new CellCoord(1, 1)));

        // Proposer cannot approve their own word
        var selfApprove = proposed.ResolveProposal(P1.Id, approve: true, Guid.NewGuid(), Now);
        Assert.False(selfApprove.IsSuccess);
        Assert.Equal("cannot_resolve_own_proposal", selfApprove.Error!.Code);

        // Reject returns turn to proposer without mutating board
        var rejected = proposed.ResolveProposal(P2.Id, approve: false, Guid.NewGuid(), Now).Value!;
        Assert.Equal(GameStatus.Active, rejected.Status);
        Assert.Equal(PlayerSlot.Player1, rejected.ActiveSlot);
        Assert.Equal(0, rejected.Player1Score);
        Assert.Equal(Board.EmptyCell, rejected.Board.GetCell(new CellCoord(1, 1)));

        // Approve commits letter, awards points, marks manual approval, flips turn
        var approved = proposed.ResolveProposal(P2.Id, approve: true, Guid.NewGuid(), Now).Value!;
        Assert.Equal(GameStatus.Active, approved.Status);
        Assert.Equal(PlayerSlot.Player2, approved.ActiveSlot);
        Assert.Equal(3, approved.Player1Score);
        Assert.True(approved.PlayedWords[0].WasApprovedManually);
        Assert.Equal('О', approved.Board.GetCell(new CellCoord(1, 1)));
    }

    [Fact]
    public void TwoConsecutivePasses_CompletesGame()
    {
        var game = Create5x5("БАЛДА");
        var afterFirst = game.SubmitMove(
            P1.Id,
            new CellCoord(1, 1),
            "Б",
            [new CellCoord(1, 1), new CellCoord(2, 1), new CellCoord(2, 2)],
            isKnownWord: true,
            Guid.NewGuid(),
            Now).Value!;

        var pass1 = afterFirst.PassTurn(P2.Id, Guid.NewGuid(), Now).Value!;
        Assert.Equal(GameStatus.Active, pass1.Status);
        Assert.Equal(1, pass1.ConsecutivePasses);

        var pass2 = pass1.PassTurn(P1.Id, Guid.NewGuid(), Now).Value!;
        Assert.Equal(GameStatus.Completed, pass2.Status);
        Assert.Equal(PlayerSlot.Player1, pass2.WinnerSlot);
    }

    [Fact]
    public void Resign_CompletesGameAndAwardsOpponent()
    {
        var game = Create5x5("БАЛДА");
        var resigned = game.Resign(P1.Id, Guid.NewGuid(), Now).Value!;
        Assert.Equal(GameStatus.Completed, resigned.Status);
        Assert.True(resigned.EndedByResignation);
        Assert.Equal(PlayerSlot.Player2, resigned.WinnerSlot);
    }

    [Fact]
    public void SevenBySevenBoard_PlacesSeedOnMiddleRow()
    {
        var game = Game.Start(GameId.NewId(), BoardSize.SevenBySeven, "АБРИКОС", P1, P2, PlayerSlot.Player1, Now).Value!;
        Assert.Equal(7, game.Board.Dimension);
        Assert.Equal('А', game.Board.GetCell(new CellCoord(3, 0)));
        Assert.Equal('С', game.Board.GetCell(new CellCoord(3, 6)));
    }

    [Theory]
    [InlineData("terracotta")]
    [InlineData("teal")]
    [InlineData("plum")]
    [InlineData("cobalt")]
    [InlineData("olive")]
    [InlineData("ochre")]
    [InlineData("crimson")]
    [InlineData("indigo")]
    public void PlayerColors_AcceptsKnownKeys(string key)
    {
        Assert.True(PlayerColors.IsValid(key));
        Assert.Equal(key, PlayerColors.NormalizeOrDefault(key, PlayerSlot.Player1));
    }

    [Theory]
    [InlineData("")]
    [InlineData("neon-pink")]
    [InlineData("#ff0000")]
    public void PlayerColors_RejectsUnknownKeysAndFallsBack(string key)
    {
        Assert.False(PlayerColors.IsValid(key));
        Assert.Equal(PlayerColors.Terracotta, PlayerColors.NormalizeOrDefault(key, PlayerSlot.Player1));
        Assert.Equal(PlayerColors.Teal, PlayerColors.NormalizeOrDefault(key, PlayerSlot.Player2));
    }
}
