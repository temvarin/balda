using System.Collections.Immutable;
using Balda.Domain.Rules;

namespace Balda.Domain.Model;

/// <summary>
/// Immutable square Balda grid stored row-major. Empty cells are represented as '\0'.
/// </summary>
public sealed class Board
{
    public const char EmptyCell = '\0';

    private static readonly (int RowDelta, int ColDelta)[] OrthogonalOffsets =
    [
        (-1, 0),
        (1, 0),
        (0, -1),
        (0, 1),
    ];

    private readonly ImmutableArray<char> _cells;

    private Board(BoardSize size, ImmutableArray<char> cells)
    {
        Size = size;
        _cells = cells;
    }

    public BoardSize Size { get; }
    public int Dimension => (int)Size;
    public int TotalCells => Dimension * Dimension;
    public ImmutableArray<char> Cells => _cells;

    public int EmptyCellCount
    {
        get
        {
            var count = 0;
            foreach (var c in _cells)
            {
                if (c == EmptyCell)
                {
                    count++;
                }
            }

            return count;
        }
    }

    public bool IsFull => EmptyCellCount == 0;

    public static DomainResult<Board> CreateWithSeed(BoardSize size, string seedWord)
    {
        if (size is not (BoardSize.FiveByFive or BoardSize.SevenBySeven))
        {
            return DomainResult<Board>.Failure(DomainError.InvalidBoardSize());
        }

        var dim = (int)size;
        if (!RussianAlphabet.TryNormalizeWord(seedWord, out var normalized) || normalized.Length != dim)
        {
            return DomainResult<Board>.Failure(DomainError.InvalidSeedWord(dim));
        }

        var buffer = new char[dim * dim];
        var middleRow = dim / 2;
        for (var col = 0; col < dim; col++)
        {
            buffer[(middleRow * dim) + col] = normalized[col];
        }

        return DomainResult<Board>.Success(new Board(size, ImmutableArray.Create(buffer)));
    }

    public static Board FromCells(BoardSize size, IEnumerable<char> cells)
    {
        var dim = (int)size;
        var array = cells.ToImmutableArray();
        if (array.Length != dim * dim)
        {
            throw new ArgumentException($"Board of size {dim}×{dim} requires {dim * dim} cells, got {array.Length}.", nameof(cells));
        }

        return new Board(size, array);
    }

    public bool IsInBounds(CellCoord coord) =>
        coord.Row >= 0 && coord.Row < Dimension && coord.Col >= 0 && coord.Col < Dimension;

    public char GetCell(CellCoord coord)
    {
        if (!IsInBounds(coord))
        {
            throw new ArgumentOutOfRangeException(nameof(coord), coord, "Cell coordinate is out of bounds.");
        }

        return _cells[(coord.Row * Dimension) + coord.Col];
    }

    public DomainResult<bool> ValidatePlacement(CellCoord coord)
    {
        if (!IsInBounds(coord))
        {
            return DomainResult<bool>.Failure(DomainError.CellOutOfBounds());
        }

        if (GetCell(coord) != EmptyCell)
        {
            return DomainResult<bool>.Failure(DomainError.CellOccupied());
        }

        var hasOccupiedNeighbor = false;
        foreach (var (dr, dc) in OrthogonalOffsets)
        {
            var neighbor = new CellCoord(coord.Row + dr, coord.Col + dc);
            if (IsInBounds(neighbor) && GetCell(neighbor) != EmptyCell)
            {
                hasOccupiedNeighbor = true;
                break;
            }
        }

        return hasOccupiedNeighbor
            ? DomainResult<bool>.Success(true)
            : DomainResult<bool>.Failure(DomainError.CellNotAdjacent());
    }

    public Board WithLetter(CellCoord coord, char normalizedLetter)
    {
        if (!IsInBounds(coord))
        {
            throw new ArgumentOutOfRangeException(nameof(coord), coord, "Cell coordinate is out of bounds.");
        }

        var index = (coord.Row * Dimension) + coord.Col;
        return new Board(Size, _cells.SetItem(index, normalizedLetter));
    }

    public string ToFlatString()
    {
        var chars = new char[_cells.Length];
        for (var i = 0; i < _cells.Length; i++)
        {
            chars[i] = _cells[i] == EmptyCell ? '.' : _cells[i];
        }

        return new string(chars);
    }

    public static Board FromFlatString(BoardSize size, string flat)
    {
        var dim = (int)size;
        if (flat.Length != dim * dim)
        {
            throw new ArgumentException($"Expected {dim * dim} cells, got {flat.Length}.", nameof(flat));
        }

        var buffer = new char[flat.Length];
        for (var i = 0; i < flat.Length; i++)
        {
            buffer[i] = flat[i] == '.' ? EmptyCell : flat[i];
        }

        return new Board(size, ImmutableArray.Create(buffer));
    }
}
