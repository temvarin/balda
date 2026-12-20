using System.Collections.Immutable;
using Balda.Domain.Rules;

namespace Balda.Domain.Model;

/// <summary>
/// Aggregate root governing a single two-player Russian Balda game.
/// Enforces turn ownership, orthogonal path invariants, word uniqueness,
/// spouse word approval flow, monotonic Version fencing, and CommandId idempotency.
/// </summary>
public sealed class Game
{
    private const int MaxConsecutivePasses = 2;

    private Game(
        GameId id,
        BoardSize boardSize,
        string seedWord,
        Board board,
        PlayerProfile player1,
        PlayerProfile player2,
        PlayerSlot activeSlot,
        GameStatus status,
        int version,
        int consecutivePasses,
        ImmutableArray<PlayedWord> playedWords,
        PendingProposal? pendingProposal,
        PlayerSlot? winnerSlot,
        bool endedByResignation,
        Guid? lastProcessedCommandId,
        DateTimeOffset createdAtUtc,
        DateTimeOffset updatedAtUtc)
    {
        Id = id;
        BoardSize = boardSize;
        SeedWord = seedWord;
        Board = board;
        Player1 = player1;
        Player2 = player2;
        ActiveSlot = activeSlot;
        Status = status;
        Version = version;
        ConsecutivePasses = consecutivePasses;
        PlayedWords = playedWords;
        PendingProposal = pendingProposal;
        WinnerSlot = winnerSlot;
        EndedByResignation = endedByResignation;
        LastProcessedCommandId = lastProcessedCommandId;
        CreatedAtUtc = createdAtUtc;
        UpdatedAtUtc = updatedAtUtc;
    }

    public GameId Id { get; }
    public BoardSize BoardSize { get; }
    public string SeedWord { get; }
    public Board Board { get; }
    public PlayerProfile Player1 { get; }
    public PlayerProfile Player2 { get; }
    public PlayerSlot ActiveSlot { get; }
    public GameStatus Status { get; }
    public int Version { get; }
    public int ConsecutivePasses { get; }
    public ImmutableArray<PlayedWord> PlayedWords { get; }
    public PendingProposal? PendingProposal { get; }
    public PlayerSlot? WinnerSlot { get; }
    public bool EndedByResignation { get; }
    public Guid? LastProcessedCommandId { get; }
    public DateTimeOffset CreatedAtUtc { get; }
    public DateTimeOffset UpdatedAtUtc { get; }

    public int Player1Score => ScoreFor(PlayerSlot.Player1);
    public int Player2Score => ScoreFor(PlayerSlot.Player2);

    public static DomainResult<Game> Start(
        GameId id,
        BoardSize boardSize,
        string seedWord,
        PlayerProfile player1,
        PlayerProfile player2,
        PlayerSlot startingSlot,
        DateTimeOffset utcNow)
    {
        var boardResult = Board.CreateWithSeed(boardSize, seedWord);
        if (!boardResult.IsSuccess)
        {
            return DomainResult<Game>.Failure(boardResult.Error!);
        }

        RussianAlphabet.TryNormalizeWord(seedWord, out var normalizedSeed);

        var game = new Game(
            id: id,
            boardSize: boardSize,
            seedWord: normalizedSeed,
            board: boardResult.Value!,
            player1: player1 with { Slot = PlayerSlot.Player1 },
            player2: player2 with { Slot = PlayerSlot.Player2 },
            activeSlot: startingSlot,
            status: GameStatus.Active,
            version: 1,
            consecutivePasses: 0,
            playedWords: ImmutableArray<PlayedWord>.Empty,
            pendingProposal: null,
            winnerSlot: null,
            endedByResignation: false,
            lastProcessedCommandId: null,
            createdAtUtc: utcNow,
            updatedAtUtc: utcNow);

        return DomainResult<Game>.Success(game);
    }

    public static Game Rehydrate(
        GameId id,
        BoardSize boardSize,
        string seedWord,
        Board board,
        PlayerProfile player1,
        PlayerProfile player2,
        PlayerSlot activeSlot,
        GameStatus status,
        int version,
        int consecutivePasses,
        ImmutableArray<PlayedWord> playedWords,
        PendingProposal? pendingProposal,
        PlayerSlot? winnerSlot,
        bool endedByResignation,
        Guid? lastProcessedCommandId,
        DateTimeOffset createdAtUtc,
        DateTimeOffset updatedAtUtc) =>
        new(
            id,
            boardSize,
            seedWord,
            board,
            player1,
            player2,
            activeSlot,
            status,
            version,
            consecutivePasses,
            playedWords,
            pendingProposal,
            winnerSlot,
            endedByResignation,
            lastProcessedCommandId,
            createdAtUtc,
            updatedAtUtc);

    public PlayerSlot? FindSlot(PlayerId playerId)
    {
        if (Player1.Id == playerId)
        {
            return PlayerSlot.Player1;
        }

        if (Player2.Id == playerId)
        {
            return PlayerSlot.Player2;
        }

        return null;
    }

    public PlayerProfile GetPlayer(PlayerSlot slot) =>
        slot == PlayerSlot.Player1 ? Player1 : Player2;

    public int ScoreFor(PlayerSlot slot)
    {
        var total = 0;
        foreach (var word in PlayedWords)
        {
            if (word.PlayedBy == slot)
            {
                total += word.Points;
            }
        }

        return total;
    }

    public bool IsWordUsed(string normalizedWord)
    {
        if (string.Equals(SeedWord, normalizedWord, StringComparison.Ordinal))
        {
            return true;
        }

        foreach (var played in PlayedWords)
        {
            if (string.Equals(played.Word, normalizedWord, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public DomainResult<Game> SubmitMove(
        PlayerId actor,
        CellCoord placement,
        string rawLetter,
        IReadOnlyList<CellCoord> rawPath,
        bool isKnownWord,
        Guid commandId,
        DateTimeOffset utcNow,
        bool allowProposal = true)
    {
        var actorSlot = FindSlot(actor);
        if (actorSlot is null)
        {
            return DomainResult<Game>.Failure(DomainError.ForbiddenPlayer());
        }

        if (commandId != Guid.Empty && LastProcessedCommandId == commandId)
        {
            return DomainResult<Game>.Success(this);
        }

        if (Status == GameStatus.Completed)
        {
            return DomainResult<Game>.Failure(DomainError.GameNotActive());
        }

        if (Status == GameStatus.AwaitingApproval)
        {
            return DomainResult<Game>.Failure(DomainError.ProposalPending());
        }

        if (actorSlot.Value != ActiveSlot)
        {
            return DomainResult<Game>.Failure(DomainError.NotYourTurn());
        }

        if (!RussianAlphabet.TryNormalizeSingleLetter(rawLetter, out var normalizedLetter))
        {
            return DomainResult<Game>.Failure(DomainError.InvalidLetter());
        }

        var placementCheck = Board.ValidatePlacement(placement);
        if (!placementCheck.IsSuccess)
        {
            return DomainResult<Game>.Failure(placementCheck.Error!);
        }

        var boardAfterPlacement = Board.WithLetter(placement, normalizedLetter);
        var pathResult = MovePath.Create(boardAfterPlacement, placement, rawPath);
        if (!pathResult.IsSuccess)
        {
            return DomainResult<Game>.Failure(pathResult.Error!);
        }

        var movePath = pathResult.Value!;
        if (IsWordUsed(movePath.Word))
        {
            return DomainResult<Game>.Failure(DomainError.WordAlreadyUsed(movePath.Word));
        }

        if (!isKnownWord)
        {
            if (!allowProposal)
            {
                return DomainResult<Game>.Failure(DomainError.WordNotInDictionary(movePath.Word));
            }

            var proposal = new PendingProposal(
                ProposedBy: actorSlot.Value,
                Word: movePath.Word,
                Points: movePath.Word.Length,
                Placement: placement,
                Letter: normalizedLetter,
                Path: movePath.Cells,
                ProposedAtUtc: utcNow);

            return DomainResult<Game>.Success(new Game(
                Id,
                BoardSize,
                SeedWord,
                Board,
                Player1,
                Player2,
                ActiveSlot,
                GameStatus.AwaitingApproval,
                Version + 1,
                ConsecutivePasses,
                PlayedWords,
                proposal,
                null,
                false,
                commandId,
                CreatedAtUtc,
                utcNow));
        }

        return DomainResult<Game>.Success(
            CommitWord(
                boardAfterPlacement,
                actorSlot.Value,
                movePath.Word,
                placement,
                normalizedLetter,
                movePath.Cells,
                wasApprovedManually: false,
                commandId,
                utcNow));
    }

    public DomainResult<Game> ResolveProposal(
        PlayerId actor,
        bool approve,
        Guid commandId,
        DateTimeOffset utcNow)
    {
        var actorSlot = FindSlot(actor);
        if (actorSlot is null)
        {
            return DomainResult<Game>.Failure(DomainError.ForbiddenPlayer());
        }

        if (commandId != Guid.Empty && LastProcessedCommandId == commandId)
        {
            return DomainResult<Game>.Success(this);
        }

        if (Status == GameStatus.Completed)
        {
            return DomainResult<Game>.Failure(DomainError.GameNotActive());
        }

        if (Status != GameStatus.AwaitingApproval || PendingProposal is null)
        {
            return DomainResult<Game>.Failure(DomainError.NoPendingProposal());
        }

        if (actorSlot.Value == PendingProposal.ProposedBy)
        {
            return DomainResult<Game>.Failure(DomainError.CannotResolveOwnProposal());
        }

        if (!approve)
        {
            return DomainResult<Game>.Success(new Game(
                Id,
                BoardSize,
                SeedWord,
                Board,
                Player1,
                Player2,
                PendingProposal.ProposedBy,
                GameStatus.Active,
                Version + 1,
                ConsecutivePasses,
                PlayedWords,
                pendingProposal: null,
                winnerSlot: null,
                endedByResignation: false,
                commandId,
                CreatedAtUtc,
                utcNow));
        }

        var boardAfterPlacement = Board.WithLetter(PendingProposal.Placement, PendingProposal.Letter);
        return DomainResult<Game>.Success(
            CommitWord(
                boardAfterPlacement,
                PendingProposal.ProposedBy,
                PendingProposal.Word,
                PendingProposal.Placement,
                PendingProposal.Letter,
                PendingProposal.Path,
                wasApprovedManually: true,
                commandId,
                utcNow));
    }

    public DomainResult<Game> PassTurn(PlayerId actor, Guid commandId, DateTimeOffset utcNow)
    {
        var actorSlot = FindSlot(actor);
        if (actorSlot is null)
        {
            return DomainResult<Game>.Failure(DomainError.ForbiddenPlayer());
        }

        if (commandId != Guid.Empty && LastProcessedCommandId == commandId)
        {
            return DomainResult<Game>.Success(this);
        }

        if (Status == GameStatus.Completed)
        {
            return DomainResult<Game>.Failure(DomainError.GameNotActive());
        }

        if (Status == GameStatus.AwaitingApproval)
        {
            return DomainResult<Game>.Failure(DomainError.ProposalPending());
        }

        if (actorSlot.Value != ActiveSlot)
        {
            return DomainResult<Game>.Failure(DomainError.NotYourTurn());
        }

        var nextPasses = ConsecutivePasses + 1;
        var completed = nextPasses >= MaxConsecutivePasses;
        var winner = completed ? ComputeWinnerByScore() : null;

        return DomainResult<Game>.Success(new Game(
            Id,
            BoardSize,
            SeedWord,
            Board,
            Player1,
            Player2,
            completed ? ActiveSlot : ActiveSlot.Opponent(),
            completed ? GameStatus.Completed : GameStatus.Active,
            Version + 1,
            nextPasses,
            PlayedWords,
            pendingProposal: null,
            winnerSlot: winner,
            endedByResignation: false,
            commandId,
            CreatedAtUtc,
            utcNow));
    }

    public DomainResult<Game> Resign(PlayerId actor, Guid commandId, DateTimeOffset utcNow)
    {
        var actorSlot = FindSlot(actor);
        if (actorSlot is null)
        {
            return DomainResult<Game>.Failure(DomainError.ForbiddenPlayer());
        }

        if (commandId != Guid.Empty && LastProcessedCommandId == commandId)
        {
            return DomainResult<Game>.Success(this);
        }

        if (Status == GameStatus.Completed)
        {
            return DomainResult<Game>.Failure(DomainError.GameNotActive());
        }

        return DomainResult<Game>.Success(new Game(
            Id,
            BoardSize,
            SeedWord,
            Board,
            Player1,
            Player2,
            ActiveSlot,
            GameStatus.Completed,
            Version + 1,
            ConsecutivePasses,
            PlayedWords,
            pendingProposal: null,
            winnerSlot: actorSlot.Value.Opponent(),
            endedByResignation: true,
            commandId,
            CreatedAtUtc,
            utcNow));
    }

    private Game CommitWord(
        Board boardAfterPlacement,
        PlayerSlot playedBy,
        string word,
        CellCoord placement,
        char letter,
        ImmutableArray<CellCoord> path,
        bool wasApprovedManually,
        Guid commandId,
        DateTimeOffset utcNow)
    {
        var entry = new PlayedWord(
            TurnNumber: PlayedWords.Length + 1,
            PlayedBy: playedBy,
            Word: word,
            Points: word.Length,
            Placement: placement,
            Letter: letter,
            Path: path,
            WasApprovedManually: wasApprovedManually,
            PlayedAtUtc: utcNow);

        var updatedWords = PlayedWords.Add(entry);
        var isCompleted = boardAfterPlacement.IsFull;
        var nextSlot = isCompleted ? playedBy : playedBy.Opponent();
        var nextStatus = isCompleted ? GameStatus.Completed : GameStatus.Active;
        var winner = isCompleted ? ComputeWinnerByScore(updatedWords) : null;

        return new Game(
            Id,
            BoardSize,
            SeedWord,
            boardAfterPlacement,
            Player1,
            Player2,
            nextSlot,
            nextStatus,
            Version + 1,
            consecutivePasses: 0,
            updatedWords,
            pendingProposal: null,
            winnerSlot: winner,
            endedByResignation: false,
            commandId,
            CreatedAtUtc,
            utcNow);
    }

    private PlayerSlot? ComputeWinnerByScore() => ComputeWinnerByScore(PlayedWords);

    private static PlayerSlot? ComputeWinnerByScore(ImmutableArray<PlayedWord> words)
    {
        var p1 = 0;
        var p2 = 0;
        foreach (var word in words)
        {
            if (word.PlayedBy == PlayerSlot.Player1)
            {
                p1 += word.Points;
            }
            else
            {
                p2 += word.Points;
            }
        }

        if (p1 == p2)
        {
            return null;
        }

        return p1 > p2 ? PlayerSlot.Player1 : PlayerSlot.Player2;
    }
}
