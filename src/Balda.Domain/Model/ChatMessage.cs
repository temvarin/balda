using System.Text;

namespace Balda.Domain.Model;

public sealed record ChatMessage(
    Guid MessageId,
    GameId GameId,
    PlayerSlot SenderSlot,
    string Text,
    DateTimeOffset SentAtUtc);

public static class ChatRules
{
    public const int MaxMessageLength = 500;
    public const int MaxStoredMessages = 200;

    public static bool TryNormalizeText(string? raw, out string normalized)
    {
        if (string.IsNullOrEmpty(raw))
        {
            normalized = string.Empty;
            return false;
        }

        var builder = new StringBuilder(raw.Length);
        var consecutiveNewlines = 0;

        for (var i = 0; i < raw.Length; i++)
        {
            var c = raw[i];
            if (c == '\r')
            {
                if (i + 1 < raw.Length && raw[i + 1] == '\n')
                {
                    i++;
                }

                c = '\n';
            }

            if (c == '\n')
            {
                consecutiveNewlines++;
                if (consecutiveNewlines <= 2)
                {
                    builder.Append('\n');
                }

                continue;
            }

            if (char.IsControl(c))
            {
                continue;
            }

            consecutiveNewlines = 0;
            builder.Append(c);
        }

        var trimmed = builder.ToString().Trim();
        if (trimmed.Length is < 1 or > MaxMessageLength)
        {
            normalized = string.Empty;
            return false;
        }

        normalized = trimmed;
        return true;
    }
}
