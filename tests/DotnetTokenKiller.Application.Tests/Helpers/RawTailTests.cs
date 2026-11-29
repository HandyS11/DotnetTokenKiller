using DotnetTokenKiller.Application.Helpers;
using FluentAssertions;
using Xunit;

namespace DotnetTokenKiller.Application.Tests.Helpers;

public class RawTailTests
{
    [Fact]
    public void Last_KeepsTheLastLines()
    {
        RawTail.Last("1\n2\n3\n", lines: 2).Should().Be("2\n3\n");
    }

    [Fact]
    public void Last_DefaultsToFortyLines()
    {
        var text = string.Concat(Enumerable.Range(1, 45).Select(i => $"line {i}\n"));

        RawTail.Last(text).Should().Be(string.Concat(Enumerable.Range(6, 40).Select(i => $"line {i}\n")));
    }

    [Fact]
    public void Last_DropsBlankLines_TerminatesTheLastOne()
    {
        RawTail.Last("a\n\n  b\nc").Should().Be("a\n  b\nc\n");
    }

    [Fact]
    public void Last_CrlfInput_MatchesLf()
    {
        const string lf = "a\n\nb\n\nc\n";

        RawTail.Last(lf.ReplaceLineEndings("\r\n"), lines: 2).Should().Be(RawTail.Last(lf, lines: 2)).And.Be("b\nc\n");
    }

    [Fact]
    public void Last_Empty()
    {
        RawTail.Last(string.Empty).Should().BeEmpty();
    }

    [Theory]
    [InlineData("a\nb\nc\n", 2, "b\nc\n")]
    [InlineData("a\nb\nc", 2, "b\nc")] // no final newline
    [InlineData("a\n\n\nd\n", 3, "\n\nd\n")] // blank lines count
    [InlineData("a\r\nb\r\n", 1, "b\r\n")] // CRLF is kept as it is
    [InlineData("one\n", 5, "one\n")] // fewer lines than asked
    [InlineData("", 3, "")]
    [InlineData("abc", 1, "abc")]
    [InlineData("\n\n\n", 1, "\n")]
    public void LastLines_ReturnsWhatTailWouldPrint(string text, int lines, string expected)
    {
        RawTail.LastLines(text, lines).Should().Be(expected);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void LastLines_ZeroOrNegative_Throws(int lines)
    {
        var act = () => RawTail.LastLines("a\n", lines);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }
}
