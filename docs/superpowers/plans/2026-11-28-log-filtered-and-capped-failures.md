# `dtk log --filtered` and capped failure listings Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `dtk log <subcommand> --filtered` prints a saved run through its filter again, with the run's own exit
code, and every text that sent a reader to the raw log now names it. A failing test run capped by `--max-lines`
lists its failures one per line when the full listing would be cut.

**Architecture:** The pipeline copies the cap into `FilterContext.MaxLines`; `DotnetTestFilter` renders once, and
again in a compact form when `OutputCap` would cut a failure listing. A new `LogRefilterUseCase` feeds a saved log's
body to `FilteredOutputPipeline` with a null tee session and a `Pipe` source, so the run is tracked and writes no
log. `LogCommand` validates the options, reads the subcommand from the log's own `# command:` line and resolves the
keyed filter, as `PipeCommand` does.

**Tech Stack:** C# / .NET 10, Spectre.Console.Cli, xUnit v3 + FluentAssertions + NSubstitute + Verify snapshots.

**Spec:** `docs/superpowers/specs/2026-11-28-usefulness-follow-ups-design.md`, items 2 and 3. Branch:
`feat/log-filtered-and-capped-failures`, off `develop` once the item 1 PR (`fix/pipe-test-verdict`) is merged.

## Global Constraints

- Item 1 is merged first. This plan consumes `public bool ExitCodeGiven { get; init; } = true;` on `FilterContext`
  and the test filter's `⚠` line for a zero exit code over declared failures. `DotnetTestFilter` is cited by symbol
  name, never by line: item 1 moved its lines.
- A new option on a settings class is a plain `bool` or `int` (`CommandSettingsAotGuardTests`). `DocsBindingTests`
  fails until every new long option appears in a docfx article.
- The tee log's header does not change: `TeeLogHeader.TryReadFields` rejects unknown keys.
- `IntegrationInstructions.AgentRules` stays four lines; its second line is re-worded, not added to, and is no
  longer than today's 127 characters. `dtk hook codex` and its `timeout` do not change.
- No corpus scenario is capped or carries work-tree changes, so `SavingsBaselineTests` and `ExamplesBindingTests`
  must stay green **without** `update-baseline` or an edited example. If one fails, the change leaked into an
  uncapped path: fix that, do not regenerate.
- Not touched, although they also say `(dtk log)`: `N warnings not shown (dtk log)` behind errors, and `… N more
  lines (dtk log)` under a failing test's `--show-output`. A filtered re-read would hide the same lines again.
- Every printed number uses `CultureInfo.InvariantCulture`. Repo rules: `TreatWarningsAsErrors`, the Sonar parity
  rules, XML doc comments on new members, file-scoped namespaces, `var`, `_camelCase`, LF line endings.
- Build, test and format with `dtk dotnet build DotnetTokenKiller.slnx`, `dtk dotnet test DotnetTokenKiller.slnx`
  (`--filter "FullyQualifiedName~ClassName"` for one class), and `dtk dotnet format DotnetTokenKiller.slnx
  --no-restore --verify-no-changes`. The CLI integration suite is slow: run it per class with `--no-build`.
- The hook rewrites `dotnet build` even in text sent through Bash, so write prose with Write/Edit, not `cat <<EOF`.
  A plain `dotnet …` whose output goes to a file (`> x.txt`) is left alone; use that to capture a fixture.

## Review Focus

1. **A log written by `dtk pipe` with no `--exit-code`** has `# exit: 0` and `# source: Pipe` whether or not the
   run failed. `--filtered` must not turn item 1's `⚠` into a `✓`. Task 4:
   `RunAsync_PipeLogWithZeroExit_LeavesTheExitCodeNotGiven`.
2. **A run dtk was killed in** leaves a log with no exit code; a reader expects no verdict from it. Task 5:
   `Run_Filtered_RefusesAnUnfinishedRun`.
3. **An agent types `dtk log test --filtered | tail -5`** out of habit. The hook must leave it alone, as it leaves
   `dtk log test | tail -5`. Task 5 adds that line to `Rewrite_ExplicitDtkNotConverted_IsReturnedUnchanged`.
4. **A saved command line whose arguments held spaces** (`--filter "FullyQualifiedName~A B"`) is stored joined by
   spaces and cannot be split back exactly. The subcommand must still resolve and nothing may throw. Task 4:
   `TryParse_ArgumentsWithSpaces_StillResolvesTheSubcommand`.
5. **The log's directory no longer exists** (a deleted worktree read with `--all`). The filter still runs; paths
   are merely shortened against the current directory. Task 4: `RunAsync_HeaderDirectoryNoLongerExists_StillFilters`.

---

### Task 1: Branch

- [ ] **Step 1:** `git checkout develop && git pull --ff-only && git checkout -b feat/log-filtered-and-capped-failures`.
- [ ] **Step 2:** `rtk proxy grep -n "ExitCodeGiven" src/DotnetTokenKiller.Domain/Filters/FilterContext.cs` prints
  the property. If it prints nothing, stop: item 1 is not merged.
- [ ] **Step 3:** If the spec or this plan is not on `develop`, `git checkout <the branch that holds them> --` both
  files and commit them: `docs: the plan for dtk log --filtered and capped failure listings`.

### Task 2: The cap reaches the filter, with one way to count lines

**Files:**
- Modify: `src/DotnetTokenKiller.Domain/Filters/FilterContext.cs`,
  `src/DotnetTokenKiller.Application/Helpers/OutputCap.cs`,
  `src/DotnetTokenKiller.Application/UseCases/FilteredOutputPipeline.cs` (`ApplyFilterSafelyAsync`).
- Test: `tests/DotnetTokenKiller.Application.Tests/Helpers/OutputCapTests.cs` and
  `UseCases/FilteredOutputPipelineTests.cs`.

**Interfaces:**
- Produces: `public int MaxLines { get; init; }` on `FilterContext` (0: no cap).
- Produces: `public static int BodyLineCount(string text)` on `OutputCap`: the lines before the last line, counted
  as `Truncate` counts them (split on `\n`, a trailing empty line dropped, `\r` ignored). `Truncate` is rewritten on
  top of it and cuts if and only if `maxLines > 0 && BodyLineCount(text) > maxLines`.
- Decision: the pipeline, not each use case, sets the cap. A contextual filter receives `request.Context with {
  MaxLines = request.Options.Normalized().MaxLines }`, so no caller can forget it.

- [ ] **Step 1: Write the failing tests.**
  - `OutputCapTests.BodyLineCount_CountsEveryLineButTheLast`, a theory: `"a\nb\n✓ status\n"` → 2; `"✓ status\n"` →
    0; `"a\n✓ status"` → 1; `"a\r\nb\r\n✓ status\r\n"` → 2; `""` → 0.
  - `OutputCapTests.Truncate_CutsExactlyWhenBodyLineCountExceedsTheCap`, a theory over `maxLines` 0, 1, 9, 10, 11
    with the class's `Body(10)`: `Truncate(text, n, "x") == text` equals `n == 0 || BodyLineCount(text) <= n`.
  - `FilteredOutputPipelineTests.ProcessAsync_PassesTheCapToAContextualFilter`: with `FakeContextualFilter` and
    `ContextualRequest(filter, TestOptions.None) with { Options = new OutputOptions(MaxLines: 6) }`,
    `filter.ReceivedContext!.MaxLines` is 6 and its `Arguments` are still `["--filter", "X"]`; without the `with`, 0.
- [ ] **Step 2: Run them to verify they fail.** `--filter
  "FullyQualifiedName~OutputCapTests|FullyQualifiedName~FilteredOutputPipelineTests"`. Expected: compile errors.
- [ ] **Step 3: Implement** the property, `BodyLineCount`, and the `with` in `ApplyFilterSafelyAsync`.
- [ ] **Step 4: Run the two classes.** Expected: green, the existing `OutputCapTests` included.
- [ ] **Step 5: Commit.** `git commit -m "feat: give filters the --max-lines cap of their run"`.

### Task 3: A capped failing test run lists its failures one per line

**Files:**
- Modify: `src/DotnetTokenKiller.Application/Filters/DotnetTestFilter.cs`: `Apply(string, int, FilterContext)`,
  `AppendFailureBlock`, `ParseState`.
- Create: `tests/DotnetTokenKiller.Application.Tests/Fixtures/dotnet_test_twelve_failures.txt`.
- Test: `tests/DotnetTokenKiller.Application.Tests/Filters/DotnetTestFilterTests.cs`.

**Interfaces:**
- Consumes: `FilterContext.MaxLines`, `OutputCap.BodyLineCount` (Task 2); `GroupFailures`, `DescribeGroupNames`,
  `CompactMessage`, `FailureInfo` as they are.
- Produces, private to the filter: `ParseState.CompactFailures` (`bool`), `const int CompactMessageMaxLen = 120`,
  `static string CompactLocation(string sourceRef)`.

**Decisions:**
- *When.* In `Apply`, after the first `FormatOutput`: if `context.MaxLines > 0`, `state.Failures.Count > 0` and
  `OutputCap.BodyLineCount(result.Output) > context.MaxLines`, set `state.CompactFailures = true`,
  `state.ShowOutput = false`, `state.ListNames = false`, and call `FormatOutput` again with the same arguments. It
  only reads `state` (`ResolveTotals` ran in `ParseLines`). The count is the whole body, the number `OutputCap` cuts
  on, so "fits" means the same thing in both places.
- *What.* With `state.CompactFailures`, `AppendFailureBlock` writes `FAILURES ({failedCount}), one line each:` and
  one line per entry of `GroupFailures(state.Failures, false)`, every entry (no `MaxFailures` limit and no `+N more
  failures` line: the cap's footer counts what it cuts): `  {heading}{message}{location}`.
  - `heading`: `f.TestName`, without its duration; for a group, the full listing's `{n} failed the same way:
    {DescribeGroupNames(group, allNames)}`, with `allNames` computed as today.
  - `message`: ` — ` then `TextHelpers.Truncate(preset, 120)` for a `PresetMessage`, else
    `CompactMessage(f.MessageLines, CompactMessageMaxLen)`. This is the one line the full listing prints, cut
    shorter; the spec's "first line" would drop xUnit's `Expected:`/`Actual:` pair. Omitted, dash included, when empty.
  - `location`: ` ({CompactLocation(f.SourceRef)})`, omitted without a `SourceRef`. `CompactLocation` keeps what
    follows the last `/` or `\` and replaces `:line ` with `:`: `samples/X/ExceptionTests.cs:line 11` becomes
    `ExceptionTests.cs:11`.
- The status line, the failure count and the `FilterResult` flags are those of the full listing.

- [ ] **Step 1: Capture the fixture.** `dotnet test samples/SampleApp.Tests.MultiFailure > /tmp/twelve.txt 2>&1`
  (exit 1, `Failed: 12, Passed: 9`). Replace the repository's absolute path with `/test/project/root` and save it
  as the fixture; the `Fixtures/**/*.txt` glob embeds it.
- [ ] **Step 2: Write the failing tests** in `DotnetTestFilterTests`, with `private static FilterContext Capped(int
  maxLines) => new() { MaxLines = maxLines };` and the existing `VsTestFailure` and `SummaryLine` helpers, whose
  location renders as `Test.cs:{line}`.
  - `Apply_CapBelowTheFullListing_ListsOneLinePerFailure`: `VsTestFailure("MyTests.A", "boom a", 1) +
    VsTestFailure("MyTests.B", "boom b", 2) + VsTestFailure("MyTests.C", "boom c", 3) + SummaryLine(3)`, exit 1,
    `Capped(4)`. Output is exactly `"FAILURES (3), one line each:\n  MyTests.A — boom a (Test.cs:1)\n  MyTests.B —
    boom b (Test.cs:2)\n  MyTests.C — boom c (Test.cs:3)\n✗ dotnet test: 3 failed, 0 passed (1 project, 0.01s)\n"`.
  - `Apply_CapTheFullListingFits_IsTheUncappedOutput`: that input has 10 body lines. `Capped(10)` equals
    `_sut.Apply(input, exitCode: 1)` byte for byte; `Capped(9)` starts with `FAILURES (3), one line each:\n`.
  - `Apply_Compact_GroupedFailuresTakeOneLine`: five `VsTestFailure($"MyTests.T{i}", "boom")`, then
    `VsTestFailure("MyTests.Z", "other", 9)`, `SummaryLine(6)`, `Capped(2)`. Lines 2 and 3 are `  5 failed the same
    way: MyTests.T1, MyTests.T2, MyTests.T3, MyTests.T4, MyTests.T5 — boom (Test.cs:1)` and `  MyTests.Z — other
    (Test.cs:9)`.
  - `Apply_Compact_FailureWithoutALocation_HasNoParentheses`: the input of
    `Apply_FailuresWithTheSameMessageAndNoLocation_AreNotGrouped`, `Capped(3)`: line 2 is `  MyTests.T1 —
    Assert.True() Failure`. And the input of `Apply_FailuresShowingNeitherMessageNorLocation_AreNotGrouped`,
    `Capped(1)`: lines 2 and 3 are `  MyTests.A` and `  MyTests.B`.
  - `Apply_Compact_CutsTheMessageAt120Characters`: a failure whose message is 200 `x` and a second, distinct one,
    `Capped(1)`. The first line is `  MyTests.A — ` + 120 `x` + `... (Test.cs:1)`.
  - `Apply_Compact_IgnoresShowOutputAndNames`: three distinct failures with `output: "same"`, the summary `"Failed!
    - Failed: 3, Passed: 2, Skipped: 0, Total: 5, Duration: 10 ms - Tests.dll\n"`, and `new FilterContext {
    MaxLines = 2, Test = new TestOptions(Names: true, ShowOutput: true) }`. No `output:` line and no `--names`
    line; with `MaxLines = 0` the same context prints both.
  - `Apply_TwelveFailuresFixture_CappedAtSix_NamesEveryFailureOnOneLine`: the fixture, exit 1, `Capped(6)`. 14
    lines: `FAILURES (12), one line each:`; twelve matching `^  SampleApp\.Tests\.MultiFailure\.\S+.* — .+
    \(\w+\.cs:\d+\)$`; a last line starting `✗ dotnet test: 12 failed, 9 passed (1 project, `. The line of
    `ExceptionTests.Throws_InvalidOperation` ends with ` — System.InvalidOperationException : Simulated
    invalid-operation during test (ExceptionTests.cs:11)`. No `\r`. The order is the fixture's own: assert none.
- [ ] **Step 3: Run them to verify they fail.** `--filter "FullyQualifiedName~DotnetTestFilterTests"`. Expected:
  the new tests fail on today's three-line entries; everything else passes.
- [ ] **Step 4: Implement** as decided above.
- [ ] **Step 5: Run the class, then the whole Application suite.** Expected: green; `SavingsBaselineTests` and the
  snapshot tests untouched.
- [ ] **Step 6: Commit.** `git commit -m "feat: list a capped test run's failures one per line"`.

### Task 4: Filtering a saved log again (Application)

**Files:**
- Create: `SavedCommandLine.cs` and `LogRefilterUseCase.cs` in `src/DotnetTokenKiller.Application/UseCases/`.
- Modify: `FilteredOutputRequest.cs`, `FilteredOutputPipeline.cs` (`ProcessAsync`), and
  `src/DotnetTokenKiller.Application/DependencyInjection.cs` (`services.AddTransient<LogRefilterUseCase>();`).
- Test: create `SavedCommandLineTests.cs` and `LogRefilterUseCaseTests.cs` under
  `tests/DotnetTokenKiller.Application.Tests/UseCases/`; extend `FilteredOutputPipelineTests.cs`.

**Interfaces:**
- Produces: `public readonly record struct SavedCommand(string Slug, IReadOnlyList<string> Arguments);` and
  `public static bool TryParse(string commandLine, out SavedCommand command)` on the static class `SavedCommandLine`.
- Produces: `public sealed class LogRefilterUseCase(FilteredOutputPipeline pipeline)` with `public Task<int>
  RunAsync(IOutputFilter filter, SavedCommand command, LogView view, OutputOptions options, TestOptions test,
  CancellationToken cancellationToken = default)`.
- Produces, on `FilteredOutputRequest`: `public bool FromSavedLog { get; init; }` and
  `public IReadOnlyList<string> Notes { get; init; } = [];`.

**Decisions:**
- `TryParse` splits on spaces (empty entries removed), drops one leading `dotnet`, and matches the rest with
  `DotnetSubcommands.TryMatch`. `Slug` is `match.Name`; `Arguments` are the tokens after `match.TokenCount`, as
  `FilteredRunUseCase.ArgumentsAfterSubcommand` computes them. False when nothing matches.
- `RunAsync` requires `view.Entry.Header` with an exit code (`ArgumentException` otherwise; the command checks
  first). It calls `FilteredOutputPipeline.ProcessAsync` with `NullTeeSession.Instance`, so no log is written, and
  `RunSource.Pipe`, so the run is tracked as a pipe run under `command.Slug`. It returns 0 whatever that returns.
- The request: raw output `view.Body + "\n"`; exit code and `DisplayCommandLine` from the header; `FromSavedLog =
  true`; `Context = new FilterContext { Source = RunSource.Pipe, Arguments = command.Arguments, WorkingDirectory =
  header.ProjectPath, Test = test, ExitCodeGiven = !(header.Source == RunSource.Pipe && header.ExitCode == 0) }`.
  No `Changes` and no `WorkTreeChanges`: that makes `jb cleanupcode` say `changed files unknown (piped)` and a
  build list every warning.
- A body whose last line is a `TeeTruncationMarker` loses that line before filtering and adds the note `⚠ log
  truncated at its byte cap: filtered as far as it goes`.
- The pipeline writes `request.Notes`, one per line, after the cap and before the `--tee` warning: body, cap
  footer, notes, `--tee` warning, log hint, status. They are never counted or cut.

- [ ] **Step 1: Write the failing tests.**
  - `SavedCommandLineTests.TryParse_ResolvesTheSubcommandAndItsArguments`, a theory: `dotnet test tests/App.Tests
    --no-build` → `test`, `[tests/App.Tests, --no-build]`; `dotnet ef migrations add Init` → `ef migrations`,
    `[add, Init]`; `dotnet list App.slnx package --outdated` → `list package`, `[--outdated]`; `dotnet jb cleanupcode
    App.slnx` → `jb cleanupcode`, `[App.slnx]`; `dotnet build` and `build` → `build`, `[]`.
  - `TryParse_ArgumentsWithSpaces_StillResolvesTheSubcommand`: `dotnet test --filter FullyQualifiedName~A B
    --no-build` → true, `test`, `[--filter, FullyQualifiedName~A, B, --no-build]`.
  - `TryParse_UnfilteredOrEmptyCommand_IsFalse`, a theory: `dotnet msbuild App.csproj`, `dotnet`, `""`, `"   "`.
  - `LogRefilterUseCaseTests`, set up as `PipeFilterUseCaseTests` is (substitutes for `ITracker`, `IConfigProvider`
    and `IOutputFilter`, a `StringWriter` output, the `NoColorEnvironment` collection), with a helper `View(string
    body, int? exitCode = 1, RunSource source = RunSource.Run, string cwd = "/proj")` and a local contextual fake
    that records its `FilterContext`:
    - `RunAsync_FiltersTheSavedBodyWithTheSavedExitCode_AndReturnsZero`: body `"line 1\nline 2"`, exit 1. The filter
      received `("line 1\nline 2\n", 1)`; the result is 0.
    - `RunAsync_RecordsAPipeSourceRunUnderTheSubcommand`: one `RecordAsync`, with `Source == RunSource.Pipe`,
      `Command == "test"` and `Success == false`.
    - `RunAsync_GivesTheFilterTheSavedContext`: `Source` is `Pipe`, `Arguments` are the command's,
      `WorkingDirectory` is `/proj`, `Test` is the one passed, `MaxLines` is the options' 6, `ExitCodeGiven` is true,
      `Changes` and `WorkTreeChanges` are null.
    - `RunAsync_PipeLogWithZeroExit_LeavesTheExitCodeNotGiven`, a theory: (`Pipe`, 0) → false; (`Pipe`, 1) → true;
      (`Run`, 0) → true.
    - `RunAsync_TruncatedLog_DropsTheMarkerAndSaysSo`: body `"a\nb\n" + TeeTruncationMarker.Render(1048576)`. The
      filter received `"a\nb\n"`; the line before the status line is the note.
    - `RunAsync_HeaderDirectoryNoLongerExists_StillFilters`: `cwd` is a path under the temp directory that does not
      exist. Output is written and nothing throws.
    - `RunAsync_HeaderWithoutAnExitCode_Throws`: `exitCode: null` → `ArgumentException`.
  - `FilteredOutputPipelineTests.ProcessAsync_Notes_GoBeforeTheTeeWarningAndTheStatusLine`: the filter returns
    `"a\n✗ dotnet build: 1 error\n"`; the request has `Notes = ["⚠ note one", "⚠ note two"]`, `TeePath:
    "out/raw.log"` and `RawCopyFailure = "disk"`. Output: `"a\n⚠ note one\n⚠ note two\n⚠ --tee: could not write
    out/raw.log: disk\n✗ dotnet build: 1 error\n"`.
- [ ] **Step 2: Run them to verify they fail.** `--filter
  "FullyQualifiedName~SavedCommandLineTests|FullyQualifiedName~LogRefilterUseCaseTests|FullyQualifiedName~FilteredOutputPipelineTests"`.
- [ ] **Step 3: Implement** the two types, the two request properties, the notes in `ProcessAsync`, the registration.
- [ ] **Step 4: Run the three classes.** Expected: green.
- [ ] **Step 5: Commit.** `git commit -m "feat: filter a saved log again with its own exit code"`.

### Task 5: `dtk log <subcommand> --filtered`

**Files:**
- Modify: `src/DotnetTokenKiller.Cli/Commands/Settings/LogCommandSettings.cs`,
  `src/DotnetTokenKiller.Cli/Commands/LogCommand.cs`, `src/DotnetTokenKiller.Cli/CliConfigurator.cs` (add
  `.WithExample("log", DotnetSubcommands.Test, "--filtered")`).
- Test: `tests/DotnetTokenKiller.Cli.IntegrationTests/Commands/LogCommandTests.cs`, `LogIntegrationTests.cs`,
  `Snapshots/CliConfiguratorTests.Configure_LogHelp_MatchesSnapshot.verified.txt`, and
  `tests/DotnetTokenKiller.Application.Tests/Integration/Hooks/DotnetCommandRewriterTests.cs`.
- Docs: one paragraph naming `--filtered` in `docs/articles/usage.md`'s `dtk log` section, so `DocsBindingTests`
  passes; Task 7 writes the rest.

**Interfaces:**
- Consumes: `LogRefilterUseCase.RunAsync`, `SavedCommandLine.TryParse` (Task 4); `LogViewUseCase.ViewAsync`.
- Produces: on `LogCommandSettings`, `--filtered` (`bool Filtered`), `--max-lines <N>` (`int MaxLines`, default 0),
  `--names` (`bool Names`), `--show-output` (`bool ShowOutput`). Its class remark is rewritten: three of
  `OutputDisplaySettings`' options now apply under `--filtered`, and are still validated in `RunAsync`.
- Produces: `LogCommand(LogViewUseCase logView, LogRefilterUseCase refilter, IServiceProvider services,
  IConfigProvider configProvider, IAnsiConsole console, TextWriter output, IWorkingDirectory workingDirectory)`.

**Decisions.** Every usage error exits 1, as the command's others do, through `console.MarkupLine`, checked in
this order:

| Condition | Message |
|---|---|
| `--max-lines`, `--names` or `--show-output` without `--filtered` | `[red]dtk:[/] {option} applies only with --filtered` |
| `--filtered` with `--list`, `--full`, or `--lines` other than 100 | `[red]dtk:[/] --filtered cannot be combined with {option}` |
| `--max-lines` below 0 | `[red]--max-lines must be 0 or more.[/]` |
| no log, or none at that index | today's messages, unchanged |
| the log has no header | `[red]That log has no header[/] — --filtered needs the command and exit code it records. Use [bold]dtk log --full[/].` |
| the header has no exit code | `[red]That run did not finish[/] — no exit code was saved. Use [bold]dtk log[/] for its output.` |
| `TryParse` fails, or no filter is keyed to the slug | `[red]No filter for:[/] {command line}. Use [bold]dtk log[/] for its output.` |
| `--names` or `--show-output` and the slug is not `test` | `[red]dtk:[/] {option} applies only to dtk log test --filtered` |

`--lines 100` typed out cannot be told from the default and is accepted. The subcommand argument stays optional:
the filter always comes from the selected log's own command line. The query is `new LogQuery(subcommand, project,
settings.Index, Full: true)`; the filter, `services.GetKeyedService<IOutputFilter>(saved.Slug)`; the call,
`refilter.RunAsync(filter, saved, view, new OutputOptions(MaxLines: settings.MaxLines), new
TestOptions(settings.Names, settings.ShowOutput), cancellationToken)`, whose 0 the command returns.

- [ ] **Step 1: Write the failing tests.** In `LogCommandTests`, give `Create` a `params (string Key, IOutputFilter
  Filter)[] filters` argument: it registers them as keyed singletons, builds `new LogRefilterUseCase(new
  FilteredOutputPipeline(new StubTracker(), writer, config))` on the same `writer`, and passes both to the command.
  Copy `StubTracker` from `PipeCommandTests`. Assert status lines without their glyph, which `NO_COLOR` rewrites.
  - `Run_Filtered_PrintsTheSavedRunThroughItsFilter`: `Entry(5, "test")` (exit 1) whose body is two VSTest failures
    and `Failed!  - Failed: 2, Passed: 0, Skipped: 0, Total: 2, Duration: 10 ms - Tests.dll`, with `new
    DotnetTestFilter(Cwd)` keyed `DotnetSubcommands.Test`. Exit 0; the writer contains `FAILURES (2):`, ends with
    `dotnet test: 2 failed, 0 passed (1 project, 0.01s)\n` and does not contain `showing last`.
  - `Run_Filtered_HonoursIndex`: two test logs; `Index = 2` filters the older body.
  - `Run_Filtered_PassesShowOutputToTheTestFilter`: a failure with `  Standard Output Messages:\n hello\n`;
    `ShowOutput = true` makes the writer contain `output:`.
  - `Run_Filtered_Ef_UsesTheSavedVerb`: an entry built inline with slug `ef migrations`, header command `dotnet ef
    migrations list` and exit 0, and `new DotnetEfFilter(Cwd)` keyed `DotnetSubcommands.EfMigrations`. The last line
    contains `dotnet ef migrations list:`; without the saved verb it would read `dotnet ef: done`.
  - `Run_Filtered_RejectsOptionsOfTheRawView`, a theory over `List`, `Full` and `Lines = 10`: exit 1, the console
    names the option, the writer is empty.
  - `Run_FilteredOnlyOptionsWithoutFiltered_AreUsageErrors`, a theory over `MaxLines = 5`, `Names`, `ShowOutput`.
  - `Run_Filtered_TestOptionOnABuildLog_IsAUsageError`: `Names = true` on a build log names `dtk log test --filtered`.
  - `Run_Filtered_ALogOfAnUnfilteredSubcommand_IsAUsageErrorNamingDtkLog`: slug `msbuild`, command `dotnet msbuild
    App.csproj`; the console contains `No filter for:` and `dtk log`.
  - `Run_Filtered_RefusesAnUnfinishedRun`: `IncompleteEntry(5, "test", "dotnet test")` → exit 1, `did not finish`.
  - `Run_Filtered_RefusesALegacyLogWithoutAHeader`: `Entry(5, "build", cwd: null)` with `All = true` → exit 1.
  - In `LogIntegrationTests`, with a helper building twelve failures `  Failed MyTests.T{i} [1 ms]\n  Error
    Message:\n   boom {i}\n  Stack Trace:\n     at MyTests.T{i}() in /src/Tests.cs:line {i}\n\n` and the summary
    `Failed!  - Failed:    12, Passed:     9, Skipped:     0, Total:    21, Duration: 50 ms - Tests.dll (net10.0)`:
    - `LogFiltered_PrintsWhatTheRunPrintedWithoutACapAsync`: in one isolated directory, `pipe test --exit-code 1
      --max-lines 6`, then `log test --filtered` (exit 0). In a second, `pipe test --exit-code 1`. The two outputs
      are equal and end with `dotnet test: 12 failed, 9 passed (1 project, 0.05s)`.
    - `LogFiltered_WritesNoNewLogAsync`: `log --list` prints the same text before and after `log test --filtered`.
  - Add `[InlineData("dtk log test --filtered | tail -5")]` to
    `DotnetCommandRewriterTests.Rewrite_ExplicitDtkNotConverted_IsReturnedUnchanged`.
- [ ] **Step 2: Run them to verify they fail.** `--filter "FullyQualifiedName~LogCommandTests"`, then
  `LogIntegrationTests`, `CliConfiguratorTests` and `DocsBindingTests`.
- [ ] **Step 3: Implement** the settings, the checks in the table's order, the filtered path and the example.
- [ ] **Step 4: Accept the help snapshot** after reading it: four new option rows and one new example.
- [ ] **Step 5: Run** `LogCommandTests`, `LogIntegrationTests`, `CliConfiguratorTests`, `DocsBindingTests`,
  `CommandSettingsAotGuardTests`, `DotnetCommandRewriterTests`. Expected: green.
- [ ] **Step 6: Commit.** `git commit -m "feat: dtk log --filtered prints a saved run filtered again"`.

### Task 6: The cap's footer names the filtered log

**Files:**
- Modify: `src/DotnetTokenKiller.Domain/DotnetSubcommands.cs`, `FilteredOutputPipeline.cs` (`footerTarget`).
- Test: `FilteredOutputPipelineTests.cs`, `tests/DotnetTokenKiller.Application.Tests/SubcommandBindingTests.cs`,
  `LogCommandTests.cs`, `LogIntegrationTests.cs`.

**Interfaces:**
- Consumes: `FilteredOutputRequest.FromSavedLog` (Task 4).
- Produces: `public static readonly IReadOnlySet<string> NotRefilterableFromLog` on `DotnetSubcommands`, holding
  `Stryker` and `JbCleanupCode`: the filters that read a snapshot or a report file the log does not hold.

**Decision.** The target is chosen once the outcome is known:

| Situation | Footer target |
|---|---|
| no log was kept and the request is not `FromSavedLog` | `rerun without --max-lines` (unchanged) |
| a fallback or faulted filter, or a slug in `NotRefilterableFromLog` | `dtk log` (unchanged) |
| otherwise, the outcome being `Filtered` | `dtk log {CommandSlug} --filtered` |

- [ ] **Step 1: Write the failing tests.**
  - `ProcessAsync_MaxLines_FilteredRun_FooterNamesTheFilteredLog`: the filter returns `NumberedLines(10) + "✗ dotnet
    build: 1 error\n"`, `MaxLines: 3`, `SessionWithHint(...)`. Output: `"line 1\nline 2\nline 3\n… 7 more lines (dtk
    log build --filtered)\n✗ dotnet build: 1 error\n"`. With the command `dotnet list package`, the target is `dtk
    log list package --filtered`.
  - `ProcessAsync_MaxLines_SnapshotOrReportFilter_FooterKeepsPlainDtkLog`, a theory over `dotnet stryker` and
    `dotnet jb cleanupcode` → `(dtk log)`.
  - `ProcessAsync_MaxLines_FromSavedLog_FooterNamesTheFilteredLogWithoutASession`: `NullTeeSession.Instance` and
    `FromSavedLog = true` → `(dtk log build --filtered)`.
  - Update the expected footer of `ProcessAsync_RawCopyFailure_PrintsWarningBeforeStatus` to `(dtk log build
    --filtered)`. `ProcessAsync_MaxLines_CapsFallbackTail_HintStaysBeforeStatus`,
    `ProcessAsync_MaxLines_CapsFaultedFilterRawOutput` and `ProcessAsync_MaxLines_FooterSaysRerun_WhenNoLog` must
    pass unchanged.
  - `SubcommandBindingTests.NotRefilterableFromLog_NamesExactlyTheFiltersThatNeedMoreThanTheirOutput`: over
    `DotnetSubcommands.Ordered`, the subcommands whose keyed filter is an `ISnapshotFilter` or has a constructor
    parameter of type `IArtifactFileReader` are equivalent to the set.
  - `LogCommandTests.Run_Filtered_WithMaxLines_ListsFiveFailuresAndNamesItself`: a test log of twelve failures,
    `MaxLines = 6`. The writer's lines are `FAILURES (12), one line each:`, five failure lines, `… 7 more lines (dtk
    log test --filtered)` and the status line.
  - In `LogIntegrationTests.LogFiltered_PrintsWhatTheRunPrintedWithoutACapAsync`, also assert the capped pipe run's
    output: `FAILURES (12), one line each:`, the five lines `  MyTests.T{i} — boom {i} (Tests.cs:{i})` for 1 to 5,
    then `… 7 more lines (dtk log test --filtered)`.
- [ ] **Step 2: Run them to verify they fail.** `--filter
  "FullyQualifiedName~FilteredOutputPipelineTests|FullyQualifiedName~SubcommandBindingTests"`, then
  `LogCommandTests` and `LogIntegrationTests`.
- [ ] **Step 3: Implement** the set and the rule.
- [ ] **Step 4: Run** those four classes and `PipeFilterUseCaseTests`, `FilteredRunUseCaseTests`. Expected: green.
- [ ] **Step 5: Commit.** `git commit -m "feat: point a capped run's footer at dtk log --filtered"`.

### Task 7: The hint, the agent rule, the skill and the docs

**Files:**
- Modify: `src/DotnetTokenKiller.Application/Filters/MsBuildDiagnosticReport.cs` (`AppendWarningsElsewhere` and its
  doc comment), `src/DotnetTokenKiller.Application/Integration/IntegrationInstructions.cs` (`AgentRuleBullets`,
  `ReleasedCursorRuleHashes`, `ReleasedMarkdownRuleHashes`), `Integration/SharedInstructionArtifacts.cs`.
- Test, under `tests/DotnetTokenKiller.Application.Tests/`: `Filters/MsBuildDiagnosticReportTests.cs`,
  `DotnetBuildFilterTests.cs`, `DotnetPublishFilterTests.cs`, `DotnetPackFilterTests.cs`;
  `Integration/SharedInstructionArtifactsTests.cs`, `ClaudeCodeIntegratorTests.cs`,
  `GitHubCopilotIntegratorTests.cs`, `ReleasedOwnedFileHashesTests.cs`, `Hooks/DotnetProjectDetectorTests.cs`.
- Docs: `docs/articles/usage.md`, `docs/articles/ai-agent-setup.md`, `README.md`, `CHANGELOG.md`, `CLAUDE.md`.

**Exact copy:**
- Hint: `{N} warning(s) in unchanged files not shown (dtk log {verb} --filtered): …`, the verb still the run's own
  (build, publish, pack).
- Second agent rule, 127 characters like today's:
  ``- To see what a cap cut, use `dtk log build --filtered` / `dtk log test --filtered`, not a re-run; `dtk log` is the raw output.``
- Skill, `--max-lines` bullet: ``- `--max-lines N` caps the filtered body, ending with `… N more lines (dtk log
  <subcommand> --filtered)`; the status line is never cut. A capped failing test run lists its failures one per
  line.``
- Skill, `dtk log` bullet, appended: `` `--filtered` prints the run filtered again, with its own exit code; it takes
  `--max-lines` and, on a test log, `--names` and `--show-output`.``
- Skill, `dtk pipe` bullet: drop the `dtk log build --full | dtk pipe build` example. Skill, warnings paragraph:
  `` `dtk log build --filtered` lists them all.``

- [ ] **Step 1: Write the failing tests.** Replace `(dtk log {verb} --full | dtk pipe {verb})` with `(dtk log {verb}
  --filtered)` in the expectations of `MsBuildDiagnosticReportTests` (seven), `DotnetBuildFilterTests`,
  `DotnetPublishFilterTests` and `DotnetPackFilterTests` (one each). Set `GitHubCopilotIntegratorTests`' verbatim
  rule line to the new one. Replace `dtk log build --full | dtk pipe build` with `dtk log build --filtered` in
  `SharedInstructionArtifactsTests.Skill_Body_ExplainsTheChangedFilesNarrowing` and in `ClaudeCodeIntegratorTests`.
  Add `DotnetProjectDetectorTests.AgentRules_SecondRule_NamesTheFilteredLog`: the second bullet contains `dtk log
  test --filtered` and is at most 127 characters. Add `ReleasedHashes_IncludeTheV0130Bodies`: both lists contain
  the value `CurrentCursorRuleHash` and `CurrentMarkdownRuleHash` hold today, spelled out.
- [ ] **Step 2: Run them to verify they fail.** `--filter
  "FullyQualifiedName~MsBuildDiagnosticReportTests|FullyQualifiedName~Integration"`, then the three filter classes.
- [ ] **Step 3: Implement** the three texts.
- [ ] **Step 4: Move the hashes.** `CurrentCursorRule_MatchesThePinnedHash` and
  `CurrentDevinRule_MatchesThePinnedHash` now fail, as designed. The body they pinned shipped in 0.13.0 (`git diff
  v0.13.0 --stat -- src/DotnetTokenKiller.Application/Integration/IntegrationInstructions.cs` is empty before this
  task). Append the two old values to `ReleasedCursorRuleHashes` and `ReleasedMarkdownRuleHashes` with the comment
  `// 0.13.0–0.14.0`, then set the two `Current…Hash` constants to the values the failing tests print.
- [ ] **Step 5: Run the Application suite.** Expected: green, the filter snapshots untouched.
- [ ] **Step 6: Docs.**
  - `usage.md`: the hint in the build example and the sentence after it. The `dtk log` section gains `dtk log test
    --filtered` in its command block and a paragraph: what it reads (the saved exit code and arguments, every
    warning), its options and usage errors, a truncated log, and that it writes no log. The `--max-lines` section
    gets the new footer and the compact listing, with Task 6's five-failure example.
  - `ai-agent-setup.md`: the rule, in prose near the top and verbatim in the `text` block; `--filtered` in the
    sentence describing the skill. `README.md`: `dtk log test --filtered  # the newest test run, filtered again`.
  - `CHANGELOG.md` `[Unreleased]`: under Added, `dtk log <subcommand> --filtered`; under Changed, the compact
    listing of a capped failing test run, and the footer, hint and agent rule that now name `--filtered`.
  - `CLAUDE.md`, in the paragraph on dtk's own options: `FilterContext.MaxLines` and the one-line-per-failure
    listing when `OutputCap` would cut; `LogRefilterUseCase` (no tee log, a `Pipe`-source record);
    `DotnetSubcommands.NotRefilterableFromLog`.
- [ ] **Step 7: Commit.** `git commit -m "docs: point the hint, the agent rule and the docs at dtk log --filtered"`.

### Task 8: Whole-branch verification

- [ ] **Step 1:** Build, run the whole suite and the format check (Global Constraints). Expected: green, with no
  diff under `benchmarks/` or `samples/examples/`.
- [ ] **Step 2: Try it for real** with the Debug build, from a script file so the hook does not rewrite it, with
  `DTK_DB_PATH` and `DTK_TEE_DIR` pointed at a scratch directory. `dtk dotnet test
  samples/SampleApp.Tests.MultiFailure --max-lines 6` shows five one-line failures and the `--filtered` footer;
  `dtk log test --filtered` then prints the twelve failures and the same `✗` line.
- [ ] **Step 3:** Push and open the PR against `develop`. Its body lists the two user-visible changes, the three
  re-worded texts, and that installed instruction files turn stale until `dtk init <provider>` runs again.
