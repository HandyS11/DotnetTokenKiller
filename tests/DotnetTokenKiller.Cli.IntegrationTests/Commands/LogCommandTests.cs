using DotnetTokenKiller.Application.Filters;
using DotnetTokenKiller.Application.UseCases;
using DotnetTokenKiller.Cli.Commands;
using DotnetTokenKiller.Cli.Commands.Settings;
using DotnetTokenKiller.Cli.Infrastructure;
using DotnetTokenKiller.Cli.IntegrationTests.Helpers;
using DotnetTokenKiller.Domain;
using DotnetTokenKiller.Domain.Configuration;
using DotnetTokenKiller.Domain.Filters;
using DotnetTokenKiller.Domain.Tee;
using DotnetTokenKiller.Domain.Tracking;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console.Testing;
using Xunit;

namespace DotnetTokenKiller.Cli.IntegrationTests.Commands;

public sealed class LogCommandTests
{
    private static DateTimeOffset At(int minute) => new(2026, 7, 28, 9, minute, 0, TimeSpan.Zero);

    private const string Cwd = "/proj";

    private static TeeLogEntry Entry(int minute, string slug, string? cwd = Cwd, int exitCode = 1) =>
        new($"/tee/{minute}_{slug}.log",
            cwd is null ? null : new TeeLogHeader($"dotnet {slug}", cwd, exitCode, RunSource.Run, At(minute)),
            2048,
            At(minute),
            slug);

    private sealed class FakeStore(Dictionary<string, string> bodies, params TeeLogEntry[] entries) : ITeeLogStore
    {
        public Task<IReadOnlyList<TeeLogEntry>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TeeLogEntry>>([.. entries.OrderByDescending(e => e.TimestampUtc)]);

        public Task<string> ReadBodyAsync(TeeLogEntry entry, CancellationToken cancellationToken = default) =>
            Task.FromResult(bodies.TryGetValue(entry.FilePath, out var b) ? b : string.Empty);
    }

    private sealed class ThrowingBodyStore(params TeeLogEntry[] entries) : ITeeLogStore
    {
        public Task<IReadOnlyList<TeeLogEntry>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TeeLogEntry>>([.. entries.OrderByDescending(e => e.TimestampUtc)]);

        public Task<string> ReadBodyAsync(TeeLogEntry entry, CancellationToken cancellationToken = default) =>
            throw new IOException("log file deleted by rotation");
    }

    private sealed class FakeWorkingDirectory(string path) : IWorkingDirectory
    {
        public string Current => path;
    }

    private static (LogCommand command, TestConsole console, StringWriter writer) Create(
        ITeeLogStore store,
        TeeMode teeMode = TeeMode.Failures,
        params (string Key, IOutputFilter Filter)[] filters)
    {
        var console = new TestConsole();

        // Wide enough that the listing table never wraps a path or command mid-word, which would
        // make the Contain assertions below fail for reasons that have nothing to do with selection.
        console.Profile.Width = 200;

        var writer = new StringWriter();
        var config = new FakeConfigProvider(
            DtkConfig.Default with { Tee = new TeeConfig(teeMode) });
        var collection = new ServiceCollection();
        foreach (var (key, filter) in filters)
        {
            collection.AddKeyedSingleton(key, filter);
        }

        var refilter = new LogRefilterUseCase(new FilteredOutputPipeline(new StubTracker(), writer, config));
        var command = new LogCommand(
            new LogViewUseCase(store),
            refilter,
            collection.BuildServiceProvider(),
            config,
            console,
            writer,
            new FakeWorkingDirectory(Cwd));
        return (command, console, writer);
    }

    [Fact]
    public async Task Run_PrintsTheNewestLogForTheCurrentProject()
    {
        var entry = Entry(5, "build");
        var bodies = new Dictionary<string, string> { [entry.FilePath] = "line one\nline two\n" };
        var (command, _, writer) = Create(new FakeStore(bodies, entry, Entry(9, "build", cwd: "/elsewhere")));

        var exitCode = await command.RunAsync(new LogCommandSettings(), CancellationToken.None);

        exitCode.Should().Be(0);
        var output = writer.ToString();
        output.Should().Contain("dotnet build");
        output.Should().Contain("line two");
        // The newer log belongs to another project and must not be what we got.
        output.Should().NotContain("/elsewhere");
    }

    [Fact]
    public async Task Run_ReportsWhatItWithheld()
    {
        var entry = Entry(5, "build");
        var body = string.Join('\n', Enumerable.Range(1, 400).Select(i => $"line {i}")) + "\n";
        var (command, _, writer) = Create(new FakeStore(
            new Dictionary<string, string> { [entry.FilePath] = body }, entry));

        await command.RunAsync(new LogCommandSettings { Lines = 10 }, CancellationToken.None);

        var output = writer.ToString();
        output.Should().Contain("showing last 10 of 400 lines");
        output.Should().Contain("--full");
        output.Should().NotContain("line 389\n");
    }

    [Fact]
    public async Task Run_SaysShowingAllLines_WhenNothingWasWithheld()
    {
        var entry = Entry(5, "build");
        var (command, _, writer) = Create(new FakeStore(
            new Dictionary<string, string> { [entry.FilePath] = "a\nb\n" }, entry));

        await command.RunAsync(new LogCommandSettings { Lines = 100 }, CancellationToken.None);

        writer.ToString().Should().Contain("showing all 2 lines");
    }

    [Fact]
    public async Task Run_ExitsOneAndExplains_WhenTeeIsDisabled()
    {
        var (command, console, _) = Create(new FakeStore([]), TeeMode.Never);

        var exitCode = await command.RunAsync(new LogCommandSettings(), CancellationToken.None);

        exitCode.Should().Be(1);
        console.Output.Should().Contain("tee.mode");
        console.Output.Should().Contain("Never");
    }

    [Fact]
    public async Task Run_ExitsOneAndExplainsTheDefaults_WhenNoLogExists()
    {
        var (command, console, _) = Create(new FakeStore([]));

        var exitCode = await command.RunAsync(new LogCommandSettings(), CancellationToken.None);

        exitCode.Should().Be(1);
        // The reason matters more than the fact: which runs tee.mode Failures keeps. It must not
        // claim that only failed runs are saved — the latest run of each kind is kept too.
        console.Output.Should().Contain("Failures");
        console.Output.Should().Contain("latest run of each kind");
        console.Output.Should().Contain("500");
        console.Output.Should().NotContain("only failed runs");
    }

    [Fact]
    public async Task Run_NamesExcludedLegacyLogs_SoAnEmptyResultIsNotMistakenForDataLoss()
    {
        var (command, console, _) = Create(new FakeStore([], Entry(5, "build", cwd: null)));

        var exitCode = await command.RunAsync(new LogCommandSettings(), CancellationToken.None);

        exitCode.Should().Be(1);
        console.Output.Should().Contain("--all");
        console.Output.Should().Contain("1");
    }

    [Fact]
    public async Task Run_ExplainsTheSizeFloorOnly_WhenEveryRunIsAlreadyKept()
    {
        // With tee.mode Always, Failures-mode guidance would be wrong; the 500-character floor on
        // older runs is then the only retention rule left to explain.
        var (command, console, _) = Create(new FakeStore([]), TeeMode.Always);

        var exitCode = await command.RunAsync(new LogCommandSettings(), CancellationToken.None);

        exitCode.Should().Be(1);
        console.Output.Should().Contain("500");
        console.Output.Should().NotContain("Failures");
    }

    [Fact]
    public async Task Run_ListWithNoMatches_ExplainsRatherThanPrintingAnEmptyTable()
    {
        // --list takes its own path to the store, so it needs its own empty-result handling; an
        // empty table with a zero exit code would read as "nothing is wrong".
        var (command, console, _) = Create(new FakeStore([]), TeeMode.Always);

        var exitCode = await command.RunAsync(
            new LogCommandSettings { List = true, All = true }, CancellationToken.None);

        exitCode.Should().Be(1);
        console.Output.Should().Contain("no logs found");
        console.Output.Should().NotContain("no logs for this project");
    }

    [Fact]
    public async Task Run_ReportsTheAvailableCount_WhenTheIndexIsTooHigh()
    {
        var entry = Entry(5, "build");
        var (command, console, _) = Create(new FakeStore(
            new Dictionary<string, string> { [entry.FilePath] = "x\n" }, entry));

        var exitCode = await command.RunAsync(
            new LogCommandSettings { Index = 7 }, CancellationToken.None);

        exitCode.Should().Be(1);
        console.Output.Should().Contain("7");
        console.Output.Should().Contain("1");
    }

    [Fact]
    public async Task Run_ListsMatches_WhenListRequested()
    {
        var (command, console, _) = Create(new FakeStore([], Entry(5, "build"), Entry(9, "test")));

        var exitCode = await command.RunAsync(
            new LogCommandSettings { List = true }, CancellationToken.None);

        exitCode.Should().Be(0);
        console.Output.Should().Contain("build").And.Contain("test");
    }

    [Fact]
    public async Task Run_ListWins_OverIndexAndFull()
    {
        var entry = Entry(5, "build");
        var (command, console, writer) = Create(new FakeStore(
            new Dictionary<string, string> { [entry.FilePath] = "body text\n" }, entry));

        var exitCode = await command.RunAsync(
            new LogCommandSettings { List = true, Full = true, Index = 1 }, CancellationToken.None);

        exitCode.Should().Be(0);
        writer.ToString().Should().NotContain("body text");
        console.Output.Should().Contain("build");
    }

    [Fact]
    public async Task Run_IncludesOtherProjects_WhenAllRequested()
    {
        var (command, console, _) = Create(new FakeStore([], Entry(9, "build", cwd: "/elsewhere")));

        var exitCode = await command.RunAsync(
            new LogCommandSettings { List = true, All = true }, CancellationToken.None);

        exitCode.Should().Be(0);
        console.Output.Should().Contain("elsewhere");
    }

    [Fact]
    public async Task Run_ListsALegacyNullHeaderEntry_WithUnknownProjectAndExitPlaceholders()
    {
        // A log written by dtk <= 0.6.0 has no header (Header is null). That is exactly what every
        // existing user sees on their first upgrade under --all, and the renderer must fall back to
        // the unknown-project and unknown-exit placeholders rather than throwing or misrendering.
        var (command, console, _) = Create(new FakeStore([], Entry(5, "build", cwd: null)));

        var exitCode = await command.RunAsync(
            new LogCommandSettings { List = true, All = true }, CancellationToken.None);

        exitCode.Should().Be(0);
        console.Output.Should().Contain("unknown");
        console.Output.Should().Contain("?");
    }

    [Fact]
    public async Task Run_RejectsAnUnknownSubcommand_AndListsTheKnownOnes()
    {
        var (command, console, _) = Create(new FakeStore([]));

        var exitCode = await command.RunAsync(
            new LogCommandSettings { Subcommand = ["banana"] }, CancellationToken.None);

        exitCode.Should().Be(1);
        console.Output.Should().Contain("banana").And.Contain("build");
    }

    [Fact]
    public async Task Run_RejectsAnInteractivePassthroughSubcommand()
    {
        // "run" is a real dotnet verb, but it is not in PassthroughSubcommands.Measurable — its
        // stdio stays attached to the terminal and it is never tee'd, so dtk log must still reject
        // it rather than widening to every known dotnet verb.
        var (command, console, _) = Create(new FakeStore([]));

        var exitCode = await command.RunAsync(
            new LogCommandSettings { Subcommand = ["run"] }, CancellationToken.None);

        exitCode.Should().Be(1);
        console.Output.Should().Contain("run").And.Contain("publish");
    }

    [Fact]
    public async Task Run_AcceptsAMeasurablePassthroughSubcommand()
    {
        // Slugged exactly as PassthroughSubcommands.CommandName(["publish"]) writes it.
        var entry = Entry(5, "publish");
        var (command, console, _) = Create(new FakeStore(
            new Dictionary<string, string> { [entry.FilePath] = "publishing...\n" }, entry, Entry(9, "build")));

        var exitCode = await command.RunAsync(
            new LogCommandSettings { Subcommand = ["publish"], List = true },
            CancellationToken.None);

        exitCode.Should().Be(0);
        console.Output.Should().Contain("publish");
    }

    [Fact]
    public async Task Run_AcceptsAMultiTokenMeasurablePassthroughSubcommand()
    {
        // PassthroughSubcommands.CommandName(["sln", "list"]) is "sln list", sanitised to "sln-list" by
        // TeeLogFileName.Sanitize — the same slug the log was actually written under. (`ef migrations`, the
        // example here before dtk filtered it, now resolves as a filtered subcommand.)
        var entry = Entry(5, "sln-list");
        var (command, console, _) = Create(new FakeStore(
            new Dictionary<string, string> { [entry.FilePath] = "App.csproj\n" }, entry, Entry(9, "build")));

        var exitCode = await command.RunAsync(
            new LogCommandSettings { Subcommand = ["sln", "list"], List = true },
            CancellationToken.None);

        exitCode.Should().Be(0);
        console.Output.Should().Contain("sln-list");
    }

    [Fact]
    public async Task Run_MatchesAMultiTokenSubcommand()
    {
        var entry = Entry(5, "list-package");
        var (command, console, _) = Create(new FakeStore(
            new Dictionary<string, string> { [entry.FilePath] = "x\n" }, entry, Entry(9, "build")));

        var exitCode = await command.RunAsync(
            new LogCommandSettings { Subcommand = ["list", "package"], List = true },
            CancellationToken.None);

        exitCode.Should().Be(0);
        // The Entry helper builds its command line from the slug, so this is "dotnet list-package".
        console.Output.Should().Contain("list-package");
        console.Output.Should().NotContain("dotnet build");
    }

    [Fact]
    public async Task Run_ReportsUnavailable_WhenTheLogFileWasRotatedAwayBeforeReading()
    {
        var (command, console, _) = Create(new ThrowingBodyStore(Entry(5, "build")));

        var exitCode = await command.RunAsync(new LogCommandSettings(), CancellationToken.None);

        exitCode.Should().Be(1);
        console.Output.Should().Contain("no longer available");
        console.Output.Should().Contain("--list");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task Run_RejectsANonPositiveLineCount(int lines)
    {
        var (command, _, _) = Create(new FakeStore([]));

        var exitCode = await command.RunAsync(new LogCommandSettings { Lines = lines }, CancellationToken.None);

        exitCode.Should().Be(1);
    }

    [Fact]
    public async Task Run_RejectsANonPositiveIndex()
    {
        var (command, _, _) = Create(new FakeStore([]));

        var exitCode = await command.RunAsync(new LogCommandSettings { Index = 0 }, CancellationToken.None);

        exitCode.Should().Be(1);
    }

    /// <summary>Builds an entry shaped exactly as an abandoned session leaves one on disk.</summary>
    /// <param name="minute">The minute component used for the timestamp.</param>
    /// <param name="slug">The log's slug.</param>
    /// <param name="commandLine">The command line recorded in the header.</param>
    private static TeeLogEntry IncompleteEntry(int minute, string slug, string commandLine) =>
        new($"/tee/{minute}_{slug}_incomplete.log",
            new TeeLogHeader(commandLine, Cwd, null, RunSource.Run, At(minute)),
            2048,
            At(minute),
            slug);

    [Fact]
    public async Task Run_MarksAnUnfinishedRunAsIncomplete()
    {
        var entry = IncompleteEntry(5, "build", "dotnet build MyApp.slnx");
        var bodies = new Dictionary<string, string> { [entry.FilePath] = "compiling...\n" };
        var (command, _, writer) = Create(new FakeStore(bodies, entry));

        var exitCode = await command.RunAsync(new LogCommandSettings(), CancellationToken.None);

        exitCode.Should().Be(0);
        var output = writer.ToString();
        output.Should().Contain("incomplete");
        output.Should().Contain("run did not finish");
        output.Should().Contain("compiling...");
    }

    [Fact]
    public async Task Run_List_ShowsIncompleteInsteadOfAnExitCode()
    {
        var (command, console, _) = Create(new FakeStore(
            [],
            Entry(5, "build"),
            IncompleteEntry(9, "build", "dotnet build B.slnx")));

        await command.RunAsync(new LogCommandSettings { List = true }, CancellationToken.None);

        console.Output.Should().Contain("incomplete");
    }

    [Fact]
    public async Task Run_OmitsTheKilledNote_ForACompletedRun()
    {
        // Entry() defaults to a non-null ExitCode, i.e. a run that finished normally. The killed-run
        // note is only true for a run that never reached finalization, so it must not appear here.
        var entry = Entry(5, "build");
        var bodies = new Dictionary<string, string> { [entry.FilePath] = "done\n" };
        var (command, _, writer) = Create(new FakeStore(bodies, entry));

        var exitCode = await command.RunAsync(new LogCommandSettings(), CancellationToken.None);

        exitCode.Should().Be(0);
        writer.ToString().Should().NotContain("run did not finish");
    }

    [Fact]
    public async Task Run_OmitsTheKilledNote_ForALegacyLogWithNoHeader()
    {
        // A legacy log (Header is null, cwd: null) predates the header that would let us tell whether
        // dtk was killed. "We don't know" is a different claim from "dtk was killed", so the killed-run
        // note must not appear alongside the existing "exit unknown" placeholder for this case.
        var entry = Entry(5, "build", cwd: null);
        var bodies = new Dictionary<string, string> { [entry.FilePath] = "line one\n" };
        var (command, _, writer) = Create(new FakeStore(bodies, entry));

        // Legacy (headerless) entries are excluded from the default project-scoped view, so --all
        // is needed to select this one at all.
        var exitCode = await command.RunAsync(
            new LogCommandSettings { All = true }, CancellationToken.None);

        exitCode.Should().Be(0);
        var output = writer.ToString();
        output.Should().Contain("exit unknown");
        output.Should().NotContain("run did not finish");
    }

    [Fact]
    public async Task Run_WarnsAboutTruncatedOutput_ForATruncatedLog()
    {
        // Detection is body-based, not a header field (a header field would make a new log
        // unreadable by an older dtk sharing the same tee directory — see TeeTruncationMarker's
        // remarks): the marker is the true last line the writer ever appends, so a plain Entry()
        // with an ordinary header is enough here.
        var entry = Entry(5, "build");
        var bodies = new Dictionary<string, string>
        {
            [entry.FilePath] = "compiling...\n[dtk: output truncated at 1048576 bytes]\n"
        };
        var (command, _, writer) = Create(new FakeStore(bodies, entry));

        var exitCode = await command.RunAsync(new LogCommandSettings(), CancellationToken.None);

        exitCode.Should().Be(0);
        writer.ToString().Should().Contain("output was truncated");
    }

    [Fact]
    public async Task Run_OmitsTheTruncatedWarning_ForALogThatNeverHitTheCap()
    {
        // The warning must not appear for the overwhelming majority of logs whose body never ends
        // with the truncation marker.
        var entry = Entry(5, "build");
        var bodies = new Dictionary<string, string> { [entry.FilePath] = "done\n" };
        var (command, _, writer) = Create(new FakeStore(bodies, entry));

        var exitCode = await command.RunAsync(new LogCommandSettings(), CancellationToken.None);

        exitCode.Should().Be(0);
        writer.ToString().Should().NotContain("output was truncated");
    }

    private sealed class StubTracker : ITracker
    {
        public Task RecordAsync(CommandRecord record, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public Task WarmUpAsync(CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public Task<GainSummary> GetSummaryAsync(int days, string? projectPath,
            string? commandFilter = null, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new GainSummary(0, 0, 0, 0, 0.0,
                new Dictionary<string, CommandGainDetail>(StringComparer.Ordinal)));
        }

        public Task<IReadOnlyList<CommandRecord>> GetHistoryAsync(int days, string? projectPath,
            string? commandFilter = null, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<CommandRecord>>([]);
        }

        public Task CleanupAsync(int retentionDays, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public Task ResetAsync(CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public Task<CoverageSummary> GetCoverageAsync(int days, string? projectPath,
            string? commandFilter = null, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new CoverageSummary([], 0, 0));
        }
    }

    private const string Summary =
        "Failed!  - Failed: 2, Passed: 0, Skipped: 0, Total: 2, Duration: 10 ms - Tests.dll";

    private static string Failure(string name, int line) =>
        $"  Failed {name} [1 ms]\n  Error Message:\n   boom\n  Stack Trace:\n"
        + $"     at {name}() in /src/Tests.cs:line {line}\n\n";

    private static string TestBody(string first = "MyTests.A", string second = "MyTests.B") =>
        Failure(first, 1) + Failure(second, 2) + Summary + "\n";

    private static DotnetTestFilter TestFilter() => new(Cwd);

    private static (string Key, IOutputFilter Filter) Keyed(string key, IOutputFilter filter) => (key, filter);

    [Fact]
    public async Task Run_Filtered_PrintsTheSavedRunThroughItsFilter()
    {
        var entry = Entry(5, "test");
        var (command, _, writer) = Create(
            new FakeStore(new Dictionary<string, string> { [entry.FilePath] = TestBody() }, entry),
            TeeMode.Failures,
            Keyed(DotnetSubcommands.Test, TestFilter()));

        var exitCode = await command.RunAsync(new LogCommandSettings { Filtered = true }, CancellationToken.None);

        exitCode.Should().Be(0);
        var output = writer.ToString();
        output.Should().Contain("FAILURES (2):");
        output.Should().EndWith("dotnet test: 2 failed, 0 passed (1 project, 0.01s)\n");
        output.Should().NotContain("showing last");
    }

    [Fact]
    public async Task Run_Filtered_HonoursIndex()
    {
        var older = Entry(5, "test");
        var newer = Entry(9, "test");
        var (command, _, writer) = Create(
            new FakeStore(
                new Dictionary<string, string>
                {
                    [older.FilePath] = TestBody("Old.A", "Old.B"),
                    [newer.FilePath] = TestBody("New.A", "New.B")
                },
                older,
                newer),
            TeeMode.Failures,
            Keyed(DotnetSubcommands.Test, TestFilter()));

        await command.RunAsync(new LogCommandSettings { Filtered = true, Index = 2 }, CancellationToken.None);

        writer.ToString().Should().Contain("Old.A").And.NotContain("New.A");
    }

    [Fact]
    public async Task Run_Filtered_PassesShowOutputToTheTestFilter()
    {
        var entry = Entry(5, "test");
        const string body = "  Failed MyTests.A [1 ms]\n  Error Message:\n   boom\n  Stack Trace:\n"
            + "     at MyTests.A() in /src/Tests.cs:line 1\n  Standard Output Messages:\n hello\n\n"
            + "Failed!  - Failed: 1, Passed: 0, Skipped: 0, Total: 1, Duration: 10 ms - Tests.dll\n";
        var (command, _, writer) = Create(
            new FakeStore(new Dictionary<string, string> { [entry.FilePath] = body }, entry),
            TeeMode.Failures,
            Keyed(DotnetSubcommands.Test, TestFilter()));

        await command.RunAsync(
            new LogCommandSettings { Filtered = true, ShowOutput = true }, CancellationToken.None);

        writer.ToString().Should().Contain("output:");
    }

    [Fact]
    public async Task Run_Filtered_Ef_UsesTheSavedVerb()
    {
        var entry = new TeeLogEntry(
            "/tee/5_ef-migrations.log",
            new TeeLogHeader("dotnet ef migrations list", Cwd, 0, RunSource.Run, At(5)),
            2048,
            At(5),
            "ef migrations");
        var (command, _, writer) = Create(
            new FakeStore(
                new Dictionary<string, string> { [entry.FilePath] = "20260101000000_Init\n" }, entry),
            TeeMode.Failures,
            Keyed(DotnetSubcommands.EfMigrations, new DotnetEfFilter(Cwd)));

        var exitCode = await command.RunAsync(new LogCommandSettings { Filtered = true }, CancellationToken.None);

        exitCode.Should().Be(0);
        writer.ToString().TrimEnd('\n').Split('\n')[^1].Should().Contain("dotnet ef migrations list:");
    }

    [Theory]
    [InlineData("--list")]
    [InlineData("--full")]
    [InlineData("--lines")]
    public async Task Run_Filtered_RejectsOptionsOfTheRawView(string option)
    {
        var settings = option switch
        {
            "--list" => new LogCommandSettings { Filtered = true, List = true },
            "--full" => new LogCommandSettings { Filtered = true, Full = true },
            _ => new LogCommandSettings { Filtered = true, Lines = 10 }
        };
        var entry = Entry(5, "test");
        var (command, console, writer) = Create(
            new FakeStore(new Dictionary<string, string> { [entry.FilePath] = TestBody() }, entry),
            TeeMode.Failures,
            Keyed(DotnetSubcommands.Test, TestFilter()));

        var exitCode = await command.RunAsync(settings, CancellationToken.None);

        exitCode.Should().Be(1);
        console.Output.Should().Contain($"--filtered cannot be combined with {option}");
        writer.ToString().Should().BeEmpty();
    }

    [Theory]
    [InlineData("--max-lines")]
    [InlineData("--names")]
    [InlineData("--show-output")]
    public async Task Run_FilteredOnlyOptionsWithoutFiltered_AreUsageErrors(string option)
    {
        var settings = option switch
        {
            "--max-lines" => new LogCommandSettings { MaxLines = 5 },
            "--names" => new LogCommandSettings { Names = true },
            _ => new LogCommandSettings { ShowOutput = true }
        };
        var (command, console, writer) = Create(new FakeStore([]));

        var exitCode = await command.RunAsync(settings, CancellationToken.None);

        exitCode.Should().Be(1);
        console.Output.Should().Contain($"{option} applies only with --filtered");
        writer.ToString().Should().BeEmpty();
    }

    [Fact]
    public async Task Run_Filtered_NegativeMaxLines_IsAUsageError()
    {
        var entry = Entry(5, "test");
        var (command, console, writer) = Create(
            new FakeStore(new Dictionary<string, string> { [entry.FilePath] = TestBody() }, entry),
            TeeMode.Failures,
            Keyed(DotnetSubcommands.Test, TestFilter()));

        var exitCode = await command.RunAsync(
            new LogCommandSettings { Filtered = true, MaxLines = -1 }, CancellationToken.None);

        exitCode.Should().Be(1);
        console.Output.Should().Contain("--max-lines must be 0 or more");
        writer.ToString().Should().BeEmpty();
    }

    [Fact]
    public async Task Run_NegativeMaxLinesWithoutFiltered_SaysItAppliesOnlyWithFiltered()
    {
        var (command, console, writer) = Create(new FakeStore([]));

        var exitCode = await command.RunAsync(new LogCommandSettings { MaxLines = -1 }, CancellationToken.None);

        exitCode.Should().Be(1);
        console.Output.Should().Contain("--max-lines applies only with --filtered");
        writer.ToString().Should().BeEmpty();
    }

    [Fact]
    public async Task Run_Filtered_WithMaxLines_ListsFiveFailuresAndPointsAtARerunWithoutTheCap()
    {
        var entry = Entry(5, "test");
        var body = string.Concat(Enumerable.Range(1, 12).Select(i => Failure($"MyTests.T{i}", i)))
                   + "Failed!  - Failed:    12, Passed:     9, Skipped:     0, Total:    21, Duration: 50 ms - Tests.dll (net10.0)\n";
        var (command, _, writer) = Create(
            new FakeStore(new Dictionary<string, string> { [entry.FilePath] = body }, entry),
            TeeMode.Failures,
            Keyed(DotnetSubcommands.Test, TestFilter()));

        await command.RunAsync(
            new LogCommandSettings { Filtered = true, MaxLines = 6 }, CancellationToken.None);

        var lines = writer.ToString().TrimEnd('\n').Split('\n');
        lines[0].Should().Be("FAILURES (12), one line each:");
        lines.Skip(1).Take(5).Should().OnlyContain(line => line.StartsWith("  MyTests.T", StringComparison.Ordinal));
        lines[6].Should().Be("… 7 more lines (rerun without --max-lines)");
        lines[^1].Should().StartWith("✗ dotnet test: 12 failed");
    }

    [Fact]
    public async Task Run_Filtered_SavedTargetWithASpace_StillFindsTheFilter()
    {
        // The header's command line cannot be split again where its target held a space; the entry's own slug
        // still names the filter.
        var entry = new TeeLogEntry(
            "/tee/5_list-package.log",
            new TeeLogHeader("dotnet list My App.slnx package --outdated", Cwd, 0, RunSource.Run, At(5)),
            2048,
            At(5),
            "list-package");
        var (command, console, writer) = Create(
            new FakeStore(new Dictionary<string, string> { [entry.FilePath] = "x\n" }, entry),
            TeeMode.Failures,
            Keyed(DotnetSubcommands.ListPackage, new DotnetListPackageFilter()));

        var exitCode = await command.RunAsync(new LogCommandSettings { Filtered = true }, CancellationToken.None);

        exitCode.Should().Be(0);
        console.Output.Should().NotContain("No filter for");
        writer.ToString().Should().NotBeEmpty();
    }

    [Fact]
    public async Task Run_Filtered_TestOptionOnABuildLog_IsAUsageError()
    {
        var entry = Entry(5, "build");
        var (command, console, writer) = Create(
            new FakeStore(new Dictionary<string, string> { [entry.FilePath] = "x\n" }, entry),
            TeeMode.Failures,
            Keyed(DotnetSubcommands.Build, new DotnetBuildFilter(Cwd)));

        var exitCode = await command.RunAsync(
            new LogCommandSettings { Filtered = true, Names = true }, CancellationToken.None);

        exitCode.Should().Be(1);
        console.Output.Should().Contain("dtk log test --filtered");
        writer.ToString().Should().BeEmpty();
    }

    [Fact]
    public async Task Run_Filtered_ALogOfAnUnfilteredSubcommand_IsAUsageErrorNamingDtkLog()
    {
        var entry = new TeeLogEntry(
            "/tee/5_msbuild.log",
            new TeeLogHeader("dotnet msbuild App.csproj", Cwd, 0, RunSource.Run, At(5)),
            2048,
            At(5),
            "msbuild");
        var (command, console, _) = Create(
            new FakeStore(new Dictionary<string, string> { [entry.FilePath] = "x\n" }, entry));

        var exitCode = await command.RunAsync(new LogCommandSettings { Filtered = true }, CancellationToken.None);

        exitCode.Should().Be(1);
        console.Output.Should().Contain("No filter for:").And.Contain("dtk log");
    }

    [Fact]
    public async Task Run_Filtered_RefusesAnUnfinishedRun()
    {
        var entry = IncompleteEntry(5, "test", "dotnet test");
        var (command, console, _) = Create(
            new FakeStore(new Dictionary<string, string> { [entry.FilePath] = "x\n" }, entry),
            TeeMode.Failures,
            Keyed(DotnetSubcommands.Test, TestFilter()));

        var exitCode = await command.RunAsync(new LogCommandSettings { Filtered = true }, CancellationToken.None);

        exitCode.Should().Be(1);
        console.Output.Should().Contain("That run did not finish, or is still running");
    }

    [Fact]
    public async Task Run_Filtered_RefusesALegacyLogWithoutAHeader()
    {
        var entry = Entry(5, "build", cwd: null);
        var (command, console, writer) = Create(
            new FakeStore(new Dictionary<string, string> { [entry.FilePath] = "x\n" }, entry),
            TeeMode.Failures,
            Keyed(DotnetSubcommands.Build, new DotnetBuildFilter(Cwd)));

        var exitCode = await command.RunAsync(
            new LogCommandSettings { Filtered = true, All = true }, CancellationToken.None);

        exitCode.Should().Be(1);
        console.Output.Should().Contain("no header");
        writer.ToString().Should().BeEmpty();
    }
}
