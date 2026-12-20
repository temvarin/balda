using Balda.Domain.Model;

namespace Balda.Domain.Rules;

/// <summary>
/// Curated, WCAG-AA-verified accent color palettes players can choose from in Settings.
/// Each key maps to paired light/dark CSS tokens in Balda.Client/wwwroot/css/tokens.css.
/// </summary>
public static class PlayerColors
{
    public const string Terracotta = "terracotta";
    public const string Teal = "teal";
    public const string Plum = "plum";
    public const string Cobalt = "cobalt";
    public const string Olive = "olive";
    public const string Ochre = "ochre";
    public const string Crimson = "crimson";
    public const string Indigo = "indigo";

    public static readonly IReadOnlyList<string> AllKeys =
    [
        Terracotta,
        Teal,
        Plum,
        Cobalt,
        Olive,
        Ochre,
        Crimson,
        Indigo,
    ];

    private static readonly HashSet<string> ValidSet = new(AllKeys, StringComparer.Ordinal);

    public static string DefaultForSlot(PlayerSlot slot) =>
        slot == PlayerSlot.Player1 ? Terracotta : Teal;

    public static bool IsValid(string? key) =>
        !string.IsNullOrWhiteSpace(key) && ValidSet.Contains(key.Trim().ToLowerInvariant());

    public static string NormalizeOrDefault(string? key, PlayerSlot slot)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return DefaultForSlot(slot);
        }

        var normalized = key.Trim().ToLowerInvariant();
        return ValidSet.Contains(normalized) ? normalized : DefaultForSlot(slot);
    }
}
