using Balda.Domain.Model;
using Xunit;

namespace Balda.Domain.Tests;

public sealed class ChatRulesTests
{
    [Fact]
    public void TryNormalizeText_TrimsAndCollapsesExcessiveNewlines()
    {
        var ok = ChatRules.TryNormalizeText("  Привет!\r\n\r\n\r\n\r\nКак дела?  \0", out var normalized);
        Assert.True(ok);
        Assert.Equal("Привет!\n\nКак дела?", normalized);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \r\n\t  ")]
    [InlineData("\0\u0007")]
    public void TryNormalizeText_RejectsEmptyOrControlOnly(string? raw)
    {
        Assert.False(ChatRules.TryNormalizeText(raw, out _));
    }

    [Fact]
    public void TryNormalizeText_RejectsOverMaxLength_AndAcceptsExactMaxLength()
    {
        var exact = new string('А', ChatRules.MaxMessageLength);
        var tooLong = new string('А', ChatRules.MaxMessageLength + 1);

        Assert.True(ChatRules.TryNormalizeText(exact, out var normalized));
        Assert.Equal(ChatRules.MaxMessageLength, normalized.Length);
        Assert.False(ChatRules.TryNormalizeText(tooLong, out _));
    }
}
