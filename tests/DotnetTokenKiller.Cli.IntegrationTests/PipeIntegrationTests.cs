using DotnetTokenKiller.Cli.IntegrationTests.Helpers;
using DotnetTokenKiller.Domain;
using DotnetTokenKiller.Domain.Execution;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Xunit;

namespace DotnetTokenKiller.Cli.IntegrationTests;

public class PipeIntegrationTests
{
    private const string FailedBuildLog = """
                                          Determining projects to restore...
                                          /src/App.cs(12,20): error CS1002: ; expected [/src/App.csproj]
                                          Build FAILED.
                                              1 Error(s)
                                          """;

    /// <summary>Non-ASCII diagnostic text (accented letters and a curly apostrophe), the way a build log
    /// localized to French would read. Piped stdin must be decoded as UTF-8 regardless of the
    /// host console's code page, or these characters garble before the filter ever sees them.</summary>
    private const string NonAsciiBuildLog = """
                                            Determining projects to restore...
                                            /src/App.cs(12,20): error CS1002: Répertoire n’existe pas ; jeton attendu [/src/App.csproj]
                                            Build FAILED.
                                                1 Error(s)
                                            """;

    [Fact(Timeout = IntegrationTestHelper.DefaultTimeoutMs)]
    public async Task Pipe_Build_CondensesStdinAsync()
    {
        var (output, exitCode, _) =
            await IntegrationTestHelper.RunDtkWithStdinAsync(FailedBuildLog, "pipe", "build", "--exit-code", "1");

        exitCode.Should().Be(1, "the supplied exit code is propagated so CI still fails");
        output.Should().Contain("CS1002");
        output.Should().NotContain("Determining projects to restore", "the filter exists to drop this noise line");
    }

    [Fact(Timeout = IntegrationTestHelper.DefaultTimeoutMs)]
    public async Task Pipe_Build_PreservesNonAsciiCharactersAsync()
    {
        var (output, _, _) =
            await IntegrationTestHelper.RunDtkWithStdinAsync(NonAsciiBuildLog, "pipe", "build", "--exit-code", "1");

        output.Should().Contain("Répertoire").And.Contain(
            "n’existe pas",
            "stdin must be decoded as UTF-8, not whatever code page the host console defaults to");
    }

    [Fact(Timeout = IntegrationTestHelper.DefaultTimeoutMs)]
    public async Task Pipe_DefaultsExitCodeToZeroAsync()
    {
        var (_, exitCode, _) =
            await IntegrationTestHelper.RunDtkWithStdinAsync("Build succeeded.", "pipe", "build");

        exitCode.Should().Be(0);
    }

    [Fact(Timeout = IntegrationTestHelper.DefaultTimeoutMs)]
    public async Task Pipe_UnknownSubcommand_FailsWithKnownListAsync()
    {
        var (output, exitCode, _) =
            await IntegrationTestHelper.RunDtkWithStdinAsync("anything", "pipe", "run");

        exitCode.Should().Be(1);

        // The list is wrapped between names at 80 columns, so neither a narrow terminal nor a reader folds a
        // multi-token name such as "list package" across two lines.
        var lines = output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        lines.Should().OnlyContain(line => line.Length <= 80, output);
        foreach (var subcommand in DotnetSubcommands.Ordered)
        {
            lines.Should().Contain(line => line.Contains(subcommand, StringComparison.Ordinal), subcommand);
        }

        lines[^1].Should().EndWith("jb cleanupcode", "the list ends with the last subcommand, unfolded");
    }

    [Theory(Timeout = IntegrationTestHelper.DefaultTimeoutMs)]
    [InlineData("tool restore")]
    [InlineData("ef migrations")]
    [InlineData("ef database")]
    [InlineData("stryker")]
    [InlineData("jb cleanupcode")]
    public async Task Pipe_ToolSubcommand_IsAcceptedAsync(string subcommand)
    {
        ArgumentNullException.ThrowIfNull(subcommand);

        var (output, exitCode, dbPath) =
            await IntegrationTestHelper.RunDtkWithStdinAsync("Done.", ["pipe", .. subcommand.Split(' ')]);

        exitCode.Should().Be(0, output);
        (await IntegrationTestHelper.ReadTrackedCommandsAsync(dbPath)).Should().Equal(subcommand);
    }

    [Fact(Timeout = IntegrationTestHelper.DefaultTimeoutMs)]
    public async Task PipeJbCleanupCode_UnrecognisedFailure_ShowsTheRawTailAsync()
    {
        // Real output, exit 1: `dotnet jb cleanupcode App.csproj` where the tool manifest's jb was never restored.
        const string notRestored = "Run \"dotnet tool restore\" to make the \"jb\" command available.\n";

        var (output, exitCode, _) = await IntegrationTestHelper.RunDtkWithStdinAsync(
            notRestored, "pipe", "jb", "cleanupcode", "--exit-code", "1");

        exitCode.Should().Be(1, output);
        var lines = output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        lines.Should().Equal(
            "Run \"dotnet tool restore\" to make the \"jb\" command available.",
            "\u2717 dotnet jb cleanupcode failed (exit 1)");
    }

    [Fact(Timeout = IntegrationTestHelper.DefaultTimeoutMs)]
    public async Task Pipe_UnknownSubcommand_WithStdinLargerThanThePipeBuffer_FailsWithKnownListAsync()
    {
        // dtk rejects the subcommand without reading stdin, closing the pipe under the test's write. A small payload
        // usually fits in the pipe buffer and wins that race; one larger than any pipe buffer loses it on every OS,
        // as the small one sometimes did on Windows.
        var payload = new string('x', 1024 * 1024);

        var (output, exitCode, _) = await IntegrationTestHelper.RunDtkWithStdinAsync(payload, "pipe", "run");

        exitCode.Should().Be(1);
        output.Should().Contain("build").And.Contain("list package");
    }

    [Fact(Timeout = IntegrationTestHelper.DefaultTimeoutMs)]
    public async Task Pipe_MultiTokenSubcommand_IsAcceptedAsync()
    {
        var (_, exitCode, dbPath) = await IntegrationTestHelper.RunDtkWithStdinAsync(
            "Project 'App' has the following package references", "pipe", "list", "package");

        exitCode.Should().Be(0);
        (await IntegrationTestHelper.ReadTrackedCommandsAsync(dbPath)).Should().Contain("list package");
    }

    [Fact(Timeout = IntegrationTestHelper.DefaultTimeoutMs)]
    public async Task Pipe_RecordsPipeSourceAsync()
    {
        var (_, _, dbPath) =
            await IntegrationTestHelper.RunDtkWithStdinAsync("Build succeeded.", "pipe", "build");
        await IntegrationTestHelper.FoldTrackingJournalAsync(dbPath);

        var connectionString = new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT source FROM commands ORDER BY id";

        var source = (string?)await cmd.ExecuteScalarAsync();
        source.Should().Be("Pipe");
    }

    [Fact(Timeout = IntegrationTestHelper.DefaultTimeoutMs)]
    public async Task PipeTest_FailOnEmpty_ExitsEightAsync()
    {
        var log = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "dotnet_test_zero.txt"));

        var (output, exitCode, _) = await IntegrationTestHelper.RunDtkWithStdinAsync(
            log, "pipe", "test", "--exit-code", "0", "--fail-on-empty");

        exitCode.Should().Be(8);
        output.TrimEnd().Split('\n')[^1].Should().StartWith("\u2717");
    }

    [Theory(Timeout = IntegrationTestHelper.DefaultTimeoutMs)]
    // Output the test filter cannot read: a build log (nothing it recognises) and no output at all.
    [InlineData("dotnet_build_success.txt", "output not recognized")]
    [InlineData(null, "no output")]
    public async Task PipeTest_FailOnEmpty_FailsClosed_WhenTheOutputIsNotRecognizedAsync(string? fixture, string cause)
    {
        var log = fixture is null
            ? string.Empty
            : await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture));

        var (output, exitCode, dbPath) = await IntegrationTestHelper.RunDtkWithStdinAsync(
            log, "pipe", "test", "--fail-on-empty", "--exit-code", "0");

        exitCode.Should().Be(8, output);
        output.ReplaceLineEndings("\n").TrimEnd().Split('\n')[^1].Should().Be(
            $"✗ dotnet test: {cause} — --fail-on-empty could not confirm a test ran");
        (await ReadTrackedSuccessAsync(dbPath)).Should().Equal(false);
    }

    [Fact(Timeout = IntegrationTestHelper.DefaultTimeoutMs)]
    public async Task PipeTest_FailOnEmpty_FailsClosed_WhenTheOutputIsLocalizedAsync()
    {
        var log = await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "dotnet_test_localized_fr_pass.txt"));

        var (output, exitCode, dbPath) = await IntegrationTestHelper.RunDtkWithStdinAsync(
            log, "pipe", "test", "--fail-on-empty", "--exit-code", "0");

        exitCode.Should().Be(8, output);
        output.ReplaceLineEndings("\n").TrimEnd().Split('\n')[^1].Should().Be(
            "✗ dotnet test: output is localized (fr) — --fail-on-empty could not confirm a test ran; " +
            "run it through dtk dotnet test, or set DOTNET_CLI_UI_LANGUAGE=en");
        (await ReadTrackedSuccessAsync(dbPath)).Should().Equal(false);
    }

    [Fact(Timeout = IntegrationTestHelper.DefaultTimeoutMs)]
    public async Task PipeTest_LocalizedOutput_NamesTheLanguageUnderTheCappedTailAsync()
    {
        var log = await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "dotnet_test_localized_fr_fail.txt"));

        var (output, exitCode, _) = await IntegrationTestHelper.RunDtkWithStdinAsync(
            log, "pipe", "test", "--exit-code", "1", "--max-lines", "3");

        exitCode.Should().Be(1);
        var lines = output.ReplaceLineEndings("\n").TrimEnd().Split('\n');
        lines[..3].Should().Equal(log.ReplaceLineEndings("\n").Split('\n')[..3], "--max-lines caps the raw tail");
        lines[3].Should().MatchRegex(@"^\u2026 \d+ more lines \(");
        lines[^1].Should().Be(
            "\u2717 dotnet test failed (exit 1): output is localized (fr) \u2014 run it through dtk dotnet test, " +
            "or set DOTNET_CLI_UI_LANGUAGE=en");
    }

    [Fact(Timeout = IntegrationTestHelper.DefaultTimeoutMs)]
    public async Task PipeTest_FailedRunWithoutExitCode_ListsTheFailuresUnderAWarningAsync()
    {
        var log = await ReadFixtureAsync("dotnet_test_failures.txt");

        var (output, exitCode, _) = await IntegrationTestHelper.RunDtkWithStdinAsync(log, "pipe", "test");

        exitCode.Should().Be(0);
        output.Should().Contain("FAILURES (2):").And.NotContain("✓");
        LastLine(output).Should().Be("⚠ dotnet test: 2 failed, 41 passed (1 project, 0.23s)");
    }

    [Fact(Timeout = IntegrationTestHelper.DefaultTimeoutMs)]
    public async Task PipeTest_BuildFailedWithoutExitCode_WarnsThatAProjectDidNotBuildAsync()
    {
        var log = await ReadFixtureAsync("dotnet_test_compile_errors_mixed_passing.txt");

        var (output, exitCode, _) = await IntegrationTestHelper.RunDtkWithStdinAsync(log, "pipe", "test");

        exitCode.Should().Be(0);
        LastLine(output).Should().StartWith(
            "⚠ dotnet test: 0 failed, 3 passed · 1 project did not build (34 errors)");
    }

    [Fact(Timeout = IntegrationTestHelper.DefaultTimeoutMs)]
    public async Task PipeTest_ExplicitZeroOverAFailedSummary_WarnsAndExitsZeroAsync()
    {
        var log = await ReadFixtureAsync("dotnet_test_failures.txt");

        var (output, exitCode, _) =
            await IntegrationTestHelper.RunDtkWithStdinAsync(log, "pipe", "test", "--exit-code", "0");

        exitCode.Should().Be(0);
        LastLine(output).Should().Be("⚠ dotnet test: 2 failed, 41 passed (1 project, 0.23s)");
    }

    [Fact(Timeout = IntegrationTestHelper.DefaultTimeoutMs)]
    public async Task PipeTest_ExplicitZero_CompileErrorLinesAlone_StayPassedAsync()
    {
        var log = await ReadFixtureAsync("dotnet_test_compile_errors_mixed_passing.txt");

        var (output, exitCode, _) =
            await IntegrationTestHelper.RunDtkWithStdinAsync(log, "pipe", "test", "--exit-code", "0");

        exitCode.Should().Be(0);
        LastLine(output).Should().StartWith("✓ dotnet test: 3 passed");
    }

    [Fact(Timeout = IntegrationTestHelper.DefaultTimeoutMs)]
    public async Task PipeTest_FailOnEmpty_WithoutExitCode_BuildFailedAndNoTestRan_ExitsEightAsync()
    {
        var log = await ReadFixtureAsync("dotnet_test_compile_errors.txt");

        var (output, exitCode, _) =
            await IntegrationTestHelper.RunDtkWithStdinAsync(log, "pipe", "test", "--fail-on-empty");

        exitCode.Should().Be(8, output);
        output.Should().Contain("CS0029", "the build errors stay listed");
        LastLine(output).Should().Be(
            "✗ dotnet test: 1 project did not build (34 errors) · 1 build warning (CS0219) — --fail-on-empty could not confirm a test ran (exit 8)");
    }

    [Fact(Timeout = IntegrationTestHelper.DefaultTimeoutMs)]
    public async Task PipeTest_RunVerdictNotAPass_WithoutExitCode_ShowsTheRawTailAsync()
    {
        // A Microsoft.Testing.Platform run whose summary declares no failed test but whose verdict is "Failed!".
        const string lastLogLine =
            "Test run completed with non-success exit code: 7 (see: https://aka.ms/testingplatform/exitcodes)";
        const string log =
            "Running tests from /test/project/root/A/bin/Debug/net10.0/A.dll (net10.0|x64)\n" +
            "Running tests from /test/project/root/B/bin/Debug/net10.0/B.dll (net10.0|x64)\n" +
            "/test/project/root/A/bin/Debug/net10.0/A.dll (net10.0|x64) passed (142ms)\n" +
            "/test/project/root/B/bin/Debug/net10.0/B.dll (net10.0|x64) failed (150ms)\n" +
            "Exit code: 7\n\nTest run summary: Failed!\n  error: 1\n\n  total: 5\n  failed: 0\n  succeeded: 5\n" +
            "  skipped: 0\n  duration: 304ms\n" + lastLogLine + "\n";

        var (output, exitCode, _) = await IntegrationTestHelper.RunDtkWithStdinAsync(log, "pipe", "test");

        exitCode.Should().Be(0);
        LastLine(output).Should().NotStartWith("✓");
        output.Should().Contain(lastLogLine);
    }

    [Fact(Timeout = IntegrationTestHelper.DefaultTimeoutMs)]
    public async Task PipeTest_FailOnEmpty_WithoutExitCode_StillExitsEightAsync()
    {
        var log = await ReadFixtureAsync("dotnet_test_zero.txt");

        var (output, exitCode, _) =
            await IntegrationTestHelper.RunDtkWithStdinAsync(log, "pipe", "test", "--fail-on-empty");

        exitCode.Should().Be(8);
        LastLine(output).Should().StartWith("✗");
    }

    [Fact(Timeout = IntegrationTestHelper.DefaultTimeoutMs)]
    public async Task Pipe_NonNumericExitCode_IsUsageErrorAsync()
    {
        var (output, exitCode, _) = await IntegrationTestHelper.RunDtkWithStdinAsync(
            "Build succeeded.", "pipe", "test", "--exit-code", "abc");

        exitCode.Should().Be(ExitCodes.UsageError);
        output.Should().Contain("--exit-code needs a number");
    }

    private static Task<string> ReadFixtureAsync(string name) =>
        File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static string LastLine(string output) => output.ReplaceLineEndings("\n").TrimEnd().Split('\n')[^1];

    /// <summary>The tracked <c>success</c> column of every run recorded in <paramref name="dbPath"/>, in order.</summary>
    /// <param name="dbPath">The isolated tracking-database path a run returned.</param>
    private static async Task<IReadOnlyList<bool>> ReadTrackedSuccessAsync(string dbPath)
    {
        await IntegrationTestHelper.FoldTrackingJournalAsync(dbPath);

        var connectionString = new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT success FROM commands ORDER BY id";

        var results = new List<bool>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            results.Add(reader.GetBoolean(0));
        }

        return results;
    }
}
