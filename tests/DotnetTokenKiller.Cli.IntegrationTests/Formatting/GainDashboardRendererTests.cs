using DotnetTokenKiller.Cli.Formatting;
using DotnetTokenKiller.Domain.Tracking;
using FluentAssertions;
using Spectre.Console.Testing;
using Xunit;

namespace DotnetTokenKiller.Cli.IntegrationTests.Formatting;

public class GainDashboardRendererTests
{
    private static GainSummary MakeSummary(
        long totalBaseline = 2500,
        long totalSaved = 2100,
        TimeSpan? execTime = null)
    {
        var successDetail = new CommandGainDetail(3, 1500, 250, 1250, 83.3,
            TotalExecutionTime: TimeSpan.FromMilliseconds(1500))
        { TotalBaselineTokens = 1500 };
        var failureDetail = new CommandGainDetail(2, 1000, 150, 850, 35.0,
            TotalExecutionTime: TimeSpan.FromMilliseconds(1000))
        { TotalBaselineTokens = 1000 };
        var details = new Dictionary<string, CommandGainDetail>(StringComparer.Ordinal)
        {
            ["build"] = new(5, 2500, 400, totalSaved, 84.0, successDetail, failureDetail,
                TimeSpan.FromMilliseconds(2500))
            { TotalBaselineTokens = totalBaseline }
        };
        return new GainSummary(5, 2500, 400, totalSaved, 84.0, details,
            execTime ?? TimeSpan.FromMilliseconds(2500))
        { TotalBaselineTokens = totalBaseline };
    }

    private static TestConsole Render(GainSummary summary, string scope = "Global Scope")
    {
        var console = new TestConsole();
        GainDashboardRenderer.Render(console, summary, scope);
        return console;
    }

    [Fact]
    public void Render_Table_SeparatesCommandGroupsWithSpacerRow()
    {
        var buildOk = new CommandGainDetail(3, 1500, 250, 1250, 83.3);
        var buildFail = new CommandGainDetail(2, 1000, 150, 850, 35.0);
        var testOk = new CommandGainDetail(4, 2000, 300, 1700, 90.0);
        var details = new Dictionary<string, CommandGainDetail>(StringComparer.Ordinal)
        {
            ["build"] = new(5, 2500, 400, 2100, 70.0, buildOk, buildFail),
            ["test"] = new(4, 2000, 300, 1700, 90.0, testOk)
        };
        var summary = new GainSummary(9, 4500, 700, 3800, 80.0, details);

        var console = Render(summary);

        var lines = console.Lines.ToList();
        var okIndex = lines.FindIndex(l => l.Contains("build (ok)", StringComparison.Ordinal));
        var failIndex = lines.FindIndex(l => l.Contains("build (fail)", StringComparison.Ordinal));
        var testIndex = lines.FindIndex(l => l.Contains("test (ok)", StringComparison.Ordinal));

        failIndex.Should().Be(okIndex + 1); // same command: ok/fail rows stay adjacent
        testIndex.Should().Be(failIndex + 2); // new command: exactly one spacer row between groups
        lines[failIndex + 1].Trim().Should().BeEmpty(); // the spacer renders blank
    }

    [Fact]
    public void Render_WritesTitleWithScope()
    {
        var console = Render(MakeSummary(), "Project Scope, last 7 days");

        console.Output.Should().Contain("DTK Token Savings (Project Scope, last 7 days)");
        console.Output.Should().Contain("════");
    }

    [Fact]
    public void Render_WritesRecapBlockWithHumanUnits()
    {
        var console = Render(MakeSummary());

        console.Output.Should().Contain("Total commands:    5");
        console.Output.Should().Contain("dotnet printed:    2.5K");
        console.Output.Should().Contain("Read without dtk:  2.5K");
        console.Output.Should().Contain("Read with dtk:     400");
        console.Output.Should().Contain("Tokens saved:      2.1K (84.0%)");
        console.Output.Should().Contain("Total exec time:   2.5s (avg 500ms)");
    }

    [Fact]
    public void Render_WritesTheRecapInReadOrder()
    {
        var summary = new GainSummary(5, 2500, 400, 2100, 84.0,
            new Dictionary<string, CommandGainDetail>(StringComparer.Ordinal))
        {
            TotalBaselineTokens = 1600,
            MedianInputTokens = 319,
            MedianOutputTokens = 19
        };

        var console = Render(summary);

        string[] expected =
        [
            "Total commands:    5",
            "dotnet printed:    2.5K",
            "Read without dtk:  1.6K",
            "Read with dtk:     400",
            "Tokens saved:      1.2K (75.0%)",
            "Typical run:       319 → 19 tokens (median)"
        ];
        var lines = console.Lines.ToList();
        var indexes = expected
            .Select(e => lines.FindIndex(l => l.Contains(e, StringComparison.Ordinal)))
            .ToList();
        indexes.Should().OnlyContain(i => i >= 0);
        indexes.Should().BeInAscendingOrder();
    }

    [Fact]
    public void Render_EfficiencyMeter_FollowsTheReadPercentage()
    {
        // 1600 -> 400 is 75.0% of the baseline: 18 of 24 blocks.
        var summary = new GainSummary(5, 2500, 400, 2100, 10.0,
            new Dictionary<string, CommandGainDetail>(StringComparer.Ordinal))
        { TotalBaselineTokens = 1600 };

        var console = Render(summary);

        console.Output.Should().Contain("Efficiency meter: " + new string('█', 18) + new string('░', 6) + " 75.0%");
    }

    [Fact]
    public void Render_NegativeTotal_ShowsTheNumberAndNoPercentage()
    {
        var summary = new GainSummary(2, 0, 470, -470, 0.0,
            new Dictionary<string, CommandGainDetail>(StringComparer.Ordinal));

        var console = Render(summary);

        var saved = console.Lines.Single(l => l.Contains("Tokens saved:", StringComparison.Ordinal));
        saved.Trim().Should().Be("Tokens saved:      -470");
        saved.Should().NotContain("%");
        var meter = console.Lines.Single(l => l.Contains("Efficiency meter:", StringComparison.Ordinal));
        meter.Should().NotContain("█");
    }

    [Fact]
    public void Render_EstimatedRuns_AddsTheEstimateLine()
    {
        var summary = new GainSummary(5, 2500, 400, 2100, 84.0,
            new Dictionary<string, CommandGainDetail>(StringComparer.Ordinal))
        {
            TotalBaselineTokens = 2500,
            EstimatedBaselineRuns = 3
        };

        var console = Render(summary);

        console.Output.Should().Contain(
            "Read without dtk is estimated for 3 of 5 runs: they have no recorded baseline.");
    }

    [Fact]
    public void Render_NoEstimatedRuns_HasNoEstimateLine()
    {
        var console = Render(MakeSummary());

        console.Output.Should().NotContain("estimated");
    }

    [Fact]
    public void Render_Table_UsesTheReadBaseline()
    {
        var detail = new CommandGainDetail(1, 100_000, 500, 99_500, 99.5,
            TotalExecutionTime: TimeSpan.FromMilliseconds(200))
        { TotalBaselineTokens = 2000 };
        var details = new Dictionary<string, CommandGainDetail>(StringComparer.Ordinal)
        {
            ["build"] = new(1, 100_000, 500, 99_500, 99.5, detail, null, TimeSpan.FromMilliseconds(200))
            {
                TotalBaselineTokens = 2000
            }
        };
        var summary = new GainSummary(1, 100_000, 500, 99_500, 99.5, details, TimeSpan.FromMilliseconds(200))
        {
            TotalBaselineTokens = 2000
        };

        var console = Render(summary);

        var row = console.Lines.Single(l => l.Contains("build (ok)", StringComparison.Ordinal));
        row.Should().Contain("2.0K");
        row.Should().Contain("1.5K");
        row.Should().Contain("75.0%");
        row.Should().NotContain("100.0K");
    }

    [Fact]
    public void Render_Table_ShowsSplitRowsWithImpactBars()
    {
        var console = Render(MakeSummary());

        console.Output.Should().Contain("By Command");

        // Assert per line: the efficiency meter also contains long block runs, so a
        // whole-output Contain() would match the meter instead of the table bars.
        var okLine = console.Lines.Single(l => l.Contains("build (ok)", StringComparison.Ordinal));
        var failLine = console.Lines.Single(l => l.Contains("build (fail)", StringComparison.Ordinal));

        // ok row saved 1250 = max -> full 10-char bar; fail row 850/1250 -> 7 filled.
        okLine.Should().Contain(new string('█', 10));
        failLine.Should().Contain(new string('█', 7) + new string('░', 3));
    }

    [Fact]
    public void Render_Table_FormatsRowValuesWithUnits()
    {
        var console = Render(MakeSummary());

        console.Output.Should().Contain("1.5K"); // ok row Without Tool
        console.Output.Should().Contain("83.3%"); // ok row Saved%
        console.Output.Should().Contain("85.0%"); // fail row Saved%: 850 of 1000
    }

    [Fact]
    public void Render_Table_NegativeRow_ShowsADashForItsPercentage()
    {
        var detail = new CommandGainDetail(2, 0, 1030, -1030, 0.0,
            TotalExecutionTime: TimeSpan.FromMilliseconds(200));
        var details = new Dictionary<string, CommandGainDetail>(StringComparer.Ordinal)
        {
            ["format"] = new(2, 0, 1030, -1030, 0.0, detail, null, TimeSpan.FromMilliseconds(200))
        };
        var summary = new GainSummary(2, 0, 1030, -1030, 0.0, details, TimeSpan.FromMilliseconds(200));

        var console = Render(summary);

        console.Output.Should().Contain("-1.0K");
        // Per line: the 0% efficiency meter is also a long run of '░'.
        var row = console.Lines.Single(l => l.Contains("format (ok)", StringComparison.Ordinal));
        row.Should().Contain("—");
        row.Should().Contain(new string('░', 10)); // no fill for negative savings
        row.Should().NotContain("█");
    }

    [Fact]
    public void Render_Table_ImpactBar_MinimumOneBlockForSmallPositiveSavings()
    {
        // Same shape as MakeSummary's ok row (which is known to fit on one line without the
        // Command column wrapping); only the fail row's saved total drops from 850 to 1 so it's
        // the smallest possible positive value relative to the max (1250).
        var successDetail = new CommandGainDetail(3, 1500, 250, 1250, 83.3,
            TotalExecutionTime: TimeSpan.FromMilliseconds(1500))
        { TotalBaselineTokens = 1500 };
        var failureDetail = new CommandGainDetail(2, 1000, 150, 1, 35.0,
            TotalExecutionTime: TimeSpan.FromMilliseconds(1000))
        { TotalBaselineTokens = 151 };
        var details = new Dictionary<string, CommandGainDetail>(StringComparer.Ordinal)
        {
            ["build"] = new(5, 2500, 400, 1251, 91.0, successDetail, failureDetail,
                TimeSpan.FromMilliseconds(2500))
        };
        var summary = new GainSummary(5, 2500, 400, 1251, 91.0, details, TimeSpan.FromMilliseconds(2500));

        var console = Render(summary);

        var okLine = console.Lines.Single(l => l.Contains("build (ok)", StringComparison.Ordinal));
        var failLine = console.Lines.Single(l => l.Contains("build (fail)", StringComparison.Ordinal));

        // ok row saved 1250 = max -> full 10-block bar; fail row saved 1 -> minimum one block.
        okLine.Should().Contain(new string('█', 10));
        failLine.Should().Contain("█" + new string('░', 9));
        failLine.Should().NotContain(new string('█', 2));
    }

    [Theory]
    [InlineData(85.0, "green")]
    [InlineData(80.0, "green")]
    [InlineData(79.9, "yellow")]
    [InlineData(50.0, "yellow")]
    [InlineData(40.0, "yellow")]
    [InlineData(39.9, "red")]
    [InlineData(10.0, "red")]
    public void PctColor_MapsPercentageToColorBucket(double pct, string expectedColor)
    {
        GainDashboardRenderer.PctColor(pct).Should().Be(expectedColor);
    }

    [Theory]
    [InlineData(1250, "green")]
    [InlineData(-1030, "red")]
    [InlineData(0, "grey")]
    public void SavedColor_MapsSignToColor(long saved, string expectedColor)
    {
        GainDashboardRenderer.SavedColor(saved).Should().Be(expectedColor);
    }

    [Fact]
    public void RenderCoverage_ShowsUnfilteredTotalAndRanksEntriesInOrder()
    {
        var console = new TestConsole();
        var coverage = new CoverageSummary(
            [
                new CoverageDetail("publish", RunOutcome.PassthroughMeasured, RunSource.Run, 4, 48_000,
                    TimeSpan.FromSeconds(12)),
                new CoverageDetail("pack", RunOutcome.PassthroughMeasured, RunSource.Run, 2, 6_000,
                    TimeSpan.FromSeconds(3)),
                new CoverageDetail("watch", RunOutcome.PassthroughUnmeasured, RunSource.Run, 9, 0,
                    TimeSpan.FromSeconds(400))
            ],
            15,
            54_000);

        GainDashboardRenderer.RenderCoverage(console, coverage, "Global Scope");

        var output = console.Output;
        output.Should().Contain("publish");
        output.Should().Contain("pack");
        output.Should().Contain("watch");
        output.IndexOf("publish", StringComparison.Ordinal)
            .Should().BeLessThan(output.IndexOf("pack", StringComparison.Ordinal));
    }

    [Fact]
    public void RenderCoverage_MarksUnmeasuredRowsDistinctlyFromZeroTokenMeasuredRows()
    {
        // "0 tokens because we did not look" must not read as "0 tokens because there were none".
        var console = new TestConsole();
        var coverage = new CoverageSummary(
            [
                new CoverageDetail("watch", RunOutcome.PassthroughUnmeasured, RunSource.Run, 3, 0,
                    TimeSpan.FromSeconds(30))
            ],
            3,
            0);

        GainDashboardRenderer.RenderCoverage(console, coverage, "Global Scope");

        console.Output.Should().Contain("not measured");
    }

    [Fact]
    public void RenderCoverage_ShowsTheRunSource()
    {
        var console = new TestConsole();
        var coverage = new CoverageSummary(
            [
                new CoverageDetail("build", RunOutcome.Filtered, RunSource.Pipe, 3, 9000, TimeSpan.FromSeconds(1)),
                new CoverageDetail("build", RunOutcome.Filtered, RunSource.Run, 2, 4000, TimeSpan.FromSeconds(1))
            ],
            5,
            0);

        GainDashboardRenderer.RenderCoverage(console, coverage, "Global Scope");

        console.Output.Should().Contain("Source");

        // "Total runs:        5" also contains the substring "run", so asserting on the whole
        // output would pass even if the RunSource.Run branch of the cell ternary were deleted.
        // Instead, isolate the two "build" table rows and require one to carry "pipe" and the
        // other "run", proving both branches of the cell ternary actually rendered.
        var buildRows = console.Output
            .Split('\n')
            .Where(line => line.Contains("build", StringComparison.Ordinal))
            .ToList();

        buildRows.Should().HaveCount(2);
        buildRows.Should().ContainSingle(line => line.Contains("pipe", StringComparison.Ordinal));
        buildRows.Should().ContainSingle(line => line.Contains("run", StringComparison.Ordinal));
    }
}
