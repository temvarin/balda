namespace Balda.Domain.Rules;

/// <summary>
/// Canonical Russian alphabet rules for Balda.
/// Treats Ё and Е as equivalent (canonicalized to Е) and rejects non-Cyrillic input.
/// </summary>
public static class RussianAlphabet
{
    public const int MinWordLength = 2;
    public const int MaxWordLength = 25;

    /// <summary>
    /// Custom 3-row touch-first ЙЦУКЕН keyboard layout (32 canonical letters; Ё maps to Е).
    /// </summary>
    public static readonly IReadOnlyList<string> KeyboardRows =
    [
        "ЙЦУКЕНГШЩЗХ",
        "ФЫВАПРОЛДЖЭ",
        "ЯЧСМИТЬБЮЪ",
    ];

    public static bool IsRussianLetter(char value) =>
        value is (>= 'А' and <= 'Я') or (>= 'а' and <= 'я') or 'Ё' or 'ё';

    public static bool TryNormalizeLetter(char raw, out char normalized)
    {
        if (raw is 'ё' or 'Ё')
        {
            normalized = 'Е';
            return true;
        }

        if (raw is >= 'а' and <= 'я')
        {
            normalized = (char)(raw - ('а' - 'А'));
            return true;
        }

        if (raw is >= 'А' and <= 'Я')
        {
            normalized = raw;
            return true;
        }

        normalized = '\0';
        return false;
    }

    public static bool TryNormalizeSingleLetter(string? raw, out char normalized)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            normalized = '\0';
            return false;
        }

        var trimmed = raw.Trim();
        if (trimmed.Length != 1)
        {
            normalized = '\0';
            return false;
        }

        return TryNormalizeLetter(trimmed[0], out normalized);
    }

    public static bool TryNormalizeWord(string? raw, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            normalized = string.Empty;
            return false;
        }

        var trimmed = raw.Trim();
        if (trimmed.Length is < MinWordLength or > MaxWordLength)
        {
            normalized = string.Empty;
            return false;
        }

        var chars = new char[trimmed.Length];
        for (var i = 0; i < trimmed.Length; i++)
        {
            if (!TryNormalizeLetter(trimmed[i], out var letter))
            {
                normalized = string.Empty;
                return false;
            }

            chars[i] = letter;
        }

        normalized = new string(chars);
        return true;
    }
}
