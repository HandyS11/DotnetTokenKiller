using DotnetTokenKiller.Cli.IntegrationTests.Helpers;
using FluentAssertions;
using Xunit;

namespace DotnetTokenKiller.Cli.IntegrationTests;

public sealed class LogIntegrationTests
{
    /// <summary>Raw output long enough to clear FileTeeService's 500-character floor.</summary>
    private static string BuildOutput() =>
        string.Join('\n', Enumerable.Range(1, 60)
            .Select(i => $"/src/File{i}.cs(12,5): warning CA1822: Member does not access instance data")) + "\n";

    [Fact]
    public async Task Log_RetrievesWhatAPreviousRunTeedAsync()
    {
        var dir = IntegrationTestHelper.NewIsolatedDir();
        var raw = BuildOutput();

        var (_, pipeExit) = await IntegrationTestHelper.RunDtkWithStdinInDirAsync(
            dir, raw, "pipe", "build", "--exit-code", "1");
        pipeExit.Should().Be(1);

        var (output, exitCode) = await IntegrationTestHelper.RunDtkInDirAsync(dir, "log");

        exitCode.Should().Be(0);
        output.Should().Contain("dotnet build");
        output.Should().Contain("exit 1");
        // The retrieved detail is the raw output, not the filtered summary.
        output.Should().Contain("warning CA1822");
        output.Should().Contain("/src/File60.cs");
    }

    [Fact]
    public async Task Log_ShowsThePassingRun_AfterAFailingRunOfTheSameKindAsync()
    {
        // Regression guard (C1): with the default tee.mode Failures, the passing run's log used to
        // be deleted, so `dtk log` showed the older failure as if it were the latest run.
        var dir = IntegrationTestHelper.NewIsolatedDir();
        await IntegrationTestHelper.RunDtkWithStdinInDirAsync(
            dir, BuildOutput(), "pipe", "test", "--exit-code", "1");
        await IntegrationTestHelper.RunDtkWithStdinInDirAsync(
            dir, BuildOutput(), "pipe", "test", "--exit-code", "0");

        var (output, exitCode) = await IntegrationTestHelper.RunDtkInDirAsync(dir, "log");

        exitCode.Should().Be(0);
        output.Should().Contain("dotnet test");
        output.Should().Contain("exit 0");
        output.Should().NotContain("exit 1");
    }

    [Fact]
    public async Task Log_ForOneKind_ShowsItsLatestRun_AfterAnotherKindPassedAsync()
    {
        // One slot per kind: a passing test must not cost the passing build its log, or `dtk log
        // build` would fall back to the older failed build.
        var dir = IntegrationTestHelper.NewIsolatedDir();
        await IntegrationTestHelper.RunDtkWithStdinInDirAsync(
            dir, BuildOutput(), "pipe", "build", "--exit-code", "1");
        await IntegrationTestHelper.RunDtkWithStdinInDirAsync(
            dir, BuildOutput(), "pipe", "build", "--exit-code", "0");
        await IntegrationTestHelper.RunDtkWithStdinInDirAsync(
            dir, BuildOutput(), "pipe", "test", "--exit-code", "0");

        var (output, exitCode) = await IntegrationTestHelper.RunDtkInDirAsync(dir, "log", "build");

        exitCode.Should().Be(0);
        output.Should().Contain("dotnet build");
        output.Should().Contain("exit 0");
        output.Should().NotContain("exit 1");
    }

    [Fact]
    public async Task Log_WindowsByDefault_AndFullWidensItAsync()
    {
        var dir = IntegrationTestHelper.NewIsolatedDir();

        await IntegrationTestHelper.RunDtkWithStdinInDirAsync(
            dir, BuildOutput(), "pipe", "build", "--exit-code", "1");

        var (windowed, _) = await IntegrationTestHelper.RunDtkInDirAsync(dir, "log", "--lines", "5");
        var (full, _) = await IntegrationTestHelper.RunDtkInDirAsync(dir, "log", "--full");

        windowed.Should().Contain("showing last 5 of");
        windowed.Should().NotContain("/src/File1.cs");
        full.Should().Contain("/src/File1.cs");
        full.Length.Should().BeGreaterThan(windowed.Length);
    }

    [Fact]
    public async Task Log_ListsWhatIsAvailableAsync()
    {
        var dir = IntegrationTestHelper.NewIsolatedDir();

        await IntegrationTestHelper.RunDtkWithStdinInDirAsync(
            dir, BuildOutput(), "pipe", "build", "--exit-code", "1");

        var (output, exitCode) = await IntegrationTestHelper.RunDtkInDirAsync(dir, "log", "--list");

        exitCode.Should().Be(0);
        output.Should().Contain("build");
    }

    [Fact]
    public async Task Log_ExitsOneAndExplains_WhenNothingWasEverTeedAsync()
    {
        var dir = IntegrationTestHelper.NewIsolatedDir();

        var (output, exitCode) = await IntegrationTestHelper.RunDtkInDirAsync(dir, "log");

        exitCode.Should().Be(1);
        output.Should().Contain("no logs");
    }

    [Fact]
    public async Task Log_RecordsNothingInTheTracker_SoGainStaysHonestAsync()
    {
        var dir = IntegrationTestHelper.NewIsolatedDir();
        await IntegrationTestHelper.RunDtkWithStdinInDirAsync(
            dir, BuildOutput(), "pipe", "build", "--exit-code", "1");

        var (before, _) = await IntegrationTestHelper.RunDtkInDirAsync(dir, "gain", "--json");
        await IntegrationTestHelper.RunDtkInDirAsync(dir, "log");
        await IntegrationTestHelper.RunDtkInDirAsync(dir, "log", "--list");
        var (after, _) = await IntegrationTestHelper.RunDtkInDirAsync(dir, "gain", "--json");

        // dtk log runs no dotnet command. A row for it would have no raw output to compare
        // against and would corrupt the savings figures gain reports.
        after.Should().Be(before);
    }

    [Fact]
    public async Task Log_FiltersBySubcommandAsync()
    {
        var dir = IntegrationTestHelper.NewIsolatedDir();

        await IntegrationTestHelper.RunDtkWithStdinInDirAsync(
            dir, BuildOutput(), "pipe", "build", "--exit-code", "1");

        var (output, exitCode) = await IntegrationTestHelper.RunDtkInDirAsync(dir, "log", "test");

        // A build log exists but no test log does, so this must not fall back to the build one.
        exitCode.Should().Be(1);
        output.Should().NotContain("warning CA1822");
    }

    private static string TwelveFailures()
    {
        var body = string.Concat(Enumerable.Range(1, 12).Select(i =>
            $"  Failed MyTests.T{i} [1 ms]\n  Error Message:\n   boom {i}\n  Stack Trace:\n"
            + $"     at MyTests.T{i}() in /src/Tests.cs:line {i}\n\n"));
        return body
            + "Failed!  - Failed:    12, Passed:     9, Skipped:     0, Total:    21, Duration: 50 ms - Tests.dll (net10.0)\n";
    }

    [Fact]
    public async Task LogFiltered_PrintsWhatTheRunPrintedWithoutACapAsync()
    {
        var capped = IntegrationTestHelper.NewIsolatedDir();
        var (cappedRun, _) = await IntegrationTestHelper.RunDtkWithStdinInDirAsync(
            capped, TwelveFailures(), "pipe", "test", "--exit-code", "1", "--max-lines", "6");
        var (refiltered, refilteredExit) = await IntegrationTestHelper.RunDtkInDirAsync(
            capped, "log", "test", "--filtered");

        var uncapped = IntegrationTestHelper.NewIsolatedDir();
        var (direct, _) = await IntegrationTestHelper.RunDtkWithStdinInDirAsync(
            uncapped, TwelveFailures(), "pipe", "test", "--exit-code", "1");

        var cappedLines = cappedRun.Split('\n');
        cappedLines[0].Should().Be("FAILURES (12), one line each:");
        cappedLines.Skip(1).Take(5).Should().Equal(
            Enumerable.Range(1, 5).Select(i => $"  MyTests.T{i} — boom {i} (Tests.cs:{i})"));
        cappedLines[6].Should().Be("… 7 more lines (dtk log test --filtered)");
        refilteredExit.Should().Be(0);
        refiltered.Should().Be(direct);
        refiltered.TrimEnd('\n').Should().EndWith("dotnet test: 12 failed, 9 passed (1 project, 0.05s)");
    }

    [Fact]
    public async Task LogFiltered_InterleavedAdapterLines_PrintsCleanMessagesAsync()
    {
        var fixture = await File.ReadAllTextAsync(Path.Combine(
            AppContext.BaseDirectory, "Fixtures", "dotnet_test_twelve_failures_interleaved.txt"));
        var lines = fixture.Split('\n');
        var adapterLast = string.Join('\n', lines.Where(l => !l.StartsWith("[xUnit.net ", StringComparison.Ordinal))
            .Concat(lines.Where(l => l.StartsWith("[xUnit.net ", StringComparison.Ordinal))));

        var saved = IntegrationTestHelper.NewIsolatedDir();
        await IntegrationTestHelper.RunDtkWithStdinInDirAsync(saved, fixture, "pipe", "test", "--exit-code", "1");
        var (refiltered, _) = await IntegrationTestHelper.RunDtkInDirAsync(saved, "log", "test", "--filtered");

        var wrapped = IntegrationTestHelper.NewIsolatedDir();
        var (expected, _) = await IntegrationTestHelper.RunDtkWithStdinInDirAsync(
            wrapped, adapterLast, "pipe", "test", "--exit-code", "1");

        refiltered.Should().Be(expected).And.NotContain("xUnit.net");
    }

    [Fact]
    public async Task LogFiltered_CompactListingUnderShowOutput_PointsAtTheCommandThatShowsTheOutputAsync()
    {
        var output = string.Join('\n', Enumerable.Range(1, 6).Select(i => $" captured line {i} of the test's output"));
        var body = string.Concat(Enumerable.Range(1, 2).Select(i =>
            $"  Failed MyTests.T{i} [1 ms]\n  Error Message:\n   boom {i}\n  Stack Trace:\n"
            + $"     at MyTests.T{i}() in /src/Tests.cs:line {i}\n  Standard Output Messages:\n{output}\n\n"))
            + "Failed!  - Failed:     2, Passed:     0, Skipped:     0, Total:     2, Duration: 50 ms - Tests.dll (net10.0)\n";
        var dir = IntegrationTestHelper.NewIsolatedDir();

        var (cappedRun, _) = await IntegrationTestHelper.RunDtkWithStdinInDirAsync(
            dir, body, "pipe", "test", "--exit-code", "1", "--show-output", "--max-lines", "8");
        var (refiltered, refilteredExit) = await IntegrationTestHelper.RunDtkInDirAsync(
            dir, "log", "test", "--filtered", "--show-output");

        cappedRun.Should().StartWith("FAILURES (2), one line each:\n")
            .And.Contain("\n… one line per failure (dtk log test --filtered --show-output)\n")
            .And.NotContain("captured line");
        refilteredExit.Should().Be(0);
        refiltered.Should().Contain("output:").And.Contain("captured line 1 of the test's output");
    }

    [Fact]
    public async Task LogFiltered_WritesNoNewLogAsync()
    {
        var dir = IntegrationTestHelper.NewIsolatedDir();
        await IntegrationTestHelper.RunDtkWithStdinInDirAsync(
            dir, TwelveFailures(), "pipe", "test", "--exit-code", "1");

        var (before, _) = await IntegrationTestHelper.RunDtkInDirAsync(dir, "log", "--list");
        await IntegrationTestHelper.RunDtkInDirAsync(dir, "log", "test", "--filtered");
        var (after, _) = await IntegrationTestHelper.RunDtkInDirAsync(dir, "log", "--list");

        after.Should().Be(before);
    }
}
