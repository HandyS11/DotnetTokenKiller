using DotnetTokenKiller.Domain.Tracking;
using FluentAssertions;
using Xunit;

namespace DotnetTokenKiller.Domain.Tests;

public class ReadBaselineTests
{
    [Fact]
    public void Uncapped_BelowTheLimit_IsTheRawCount()
    {
        ReadBaseline.Uncapped(319).Should().Be(319);
    }

    [Fact]
    public void Uncapped_AboveTheLimit_IsTheLimit()
    {
        ReadBaseline.Uncapped(3_118_660).Should().Be(8000);
    }

    [Fact]
    public void Uncapped_AtTheLimit_IsTheLimit()
    {
        ReadBaseline.Uncapped(8000).Should().Be(8000);
    }

    [Fact]
    public void SavedPercentage_IsTheNetSavingOverTheBaseline()
    {
        ReadBaseline.SavedPercentage(1600, 400).Should().Be(75.0);
    }

    [Fact]
    public void SavedPercentage_NothingSaved_IsZero()
    {
        ReadBaseline.SavedPercentage(400, 400).Should().Be(0.0);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 10)]
    [InlineData(100, 130)]
    public void SavedPercentage_NoBaselineOrALoss_IsNull(long baseline, long read)
    {
        ReadBaseline.SavedPercentage(baseline, read).Should().BeNull();
    }
}
