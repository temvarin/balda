namespace Balda.Domain.Model;

public enum BoardSize
{
    FiveByFive = 5,
    SevenBySeven = 7,
}

public enum GameStatus
{
    Active = 1,
    AwaitingApproval = 2,
    Completed = 3,
}

public enum PlayerSlot
{
    Player1 = 1,
    Player2 = 2,
}

public static class PlayerSlotExtensions
{
    public static PlayerSlot Opponent(this PlayerSlot slot) =>
        slot == PlayerSlot.Player1 ? PlayerSlot.Player2 : PlayerSlot.Player1;
}

public readonly record struct GameId(string Value)
{
    public static GameId NewId() => new(Guid.NewGuid().ToString("N"));

    public static bool TryParse(string? raw, out GameId id)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 64)
        {
            id = default;
            return false;
        }

        var trimmed = raw.Trim();
        foreach (var c in trimmed)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_')
            {
                id = default;
                return false;
            }
        }

        id = new GameId(trimmed);
        return true;
    }

    public override string ToString() => Value;
}

public readonly record struct PlayerId(string Value)
{
    public override string ToString() => Value;
}

public sealed record PlayerProfile(PlayerId Id, string DisplayName, PlayerSlot Slot);

public readonly record struct CellCoord(int Row, int Col)
{
    public bool IsOrthogonallyAdjacentTo(CellCoord other)
    {
        var rowDiff = Math.Abs(Row - other.Row);
        var colDiff = Math.Abs(Col - other.Col);
        return rowDiff + colDiff == 1;
    }

    public override string ToString() => $"({Row},{Col})";
}
