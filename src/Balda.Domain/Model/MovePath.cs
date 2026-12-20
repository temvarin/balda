using System.Collections.Immutable;
using Balda.Domain.Rules;

namespace Balda.Domain.Model;

public sealed record MovePath(ImmutableArray<CellCoord> Cells, string Word)
{
    public static DomainResult<MovePath> Create(
        Board boardAfterPlacement,
        CellCoord placement,
        IReadOnlyList<CellCoord> rawPath)
    {
        if (rawPath is null || rawPath.Count < RussianAlphabet.MinWordLength)
        {
            return DomainResult<MovePath>.Failure(DomainError.PathTooShort());
        }

        var seen = new HashSet<CellCoord>();
        var containsPlacement = false;
        var letters = new char[rawPath.Count];

        for (var i = 0; i < rawPath.Count; i++)
        {
            var coord = rawPath[i];
            if (!boardAfterPlacement.IsInBounds(coord))
            {
                return DomainResult<MovePath>.Failure(DomainError.CellOutOfBounds());
            }

            if (!seen.Add(coord))
            {
                return DomainResult<MovePath>.Failure(DomainError.PathHasDuplicates());
            }

            if (i > 0 && !rawPath[i - 1].IsOrthogonallyAdjacentTo(coord))
            {
                return DomainResult<MovePath>.Failure(DomainError.PathNotOrthogonal());
            }

            var cell = boardAfterPlacement.GetCell(coord);
            if (cell == Board.EmptyCell)
            {
                return DomainResult<MovePath>.Failure(DomainError.PathContainsEmptyCell());
            }

            if (coord == placement)
            {
                containsPlacement = true;
            }

            letters[i] = cell;
        }

        if (!containsPlacement)
        {
            return DomainResult<MovePath>.Failure(DomainError.PathMissingNewLetter());
        }

        return DomainResult<MovePath>.Success(
            new MovePath(rawPath.ToImmutableArray(), new string(letters)));
    }
}

public sealed record PlayedWord(
    int TurnNumber,
    PlayerSlot PlayedBy,
    string Word,
    int Points,
    CellCoord Placement,
    char Letter,
    ImmutableArray<CellCoord> Path,
    bool WasApprovedManually,
    DateTimeOffset PlayedAtUtc);

public sealed record PendingProposal(
    PlayerSlot ProposedBy,
    string Word,
    int Points,
    CellCoord Placement,
    char Letter,
    ImmutableArray<CellCoord> Path,
    DateTimeOffset ProposedAtUtc);
