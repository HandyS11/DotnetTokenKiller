# Piped test verdict Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A test log read back through `dtk pipe test` never ends with `✓` when its own summary declares failed
tests, or when no `--exit-code` was passed and the log shows failed tests or a project that did not compile; it lists
them and ends with a `⚠` status line.

**Architecture:** Two rules in `DotnetTestFilter.FormatOutput`, sharing one helper that picks the status glyph. Rule 1
(a summary overrules a zero exit code) needs nothing new. Rule 2 needs to know the exit code was not given: `dtk pipe`
reads `--exit-code` as text so that an absent option is `null`, `PipeFilterUseCase` takes `int?`, and the fact travels
to the filter as `FilterContext.ExitCodeGiven`. `IOutputFilter.Apply` does not change and no other filter reads the flag.

**Tech Stack:** C# / .NET 10, Spectre.Console.Cli settings, xUnit v3 + FluentAssertions + NSubstitute + Verify
snapshots.

**Spec:** `docs/superpowers/specs/2026-11-28-usefulness-follow-ups-design.md`, item 1 (Design section 1). Branch:
`fix/pipe-test-verdict`, off `develop`; it already holds the spec (5bd0496).

## Global Constraints

- Pinned name, shared with the next plan (`dtk log --filtered`); do not rename:
  `public bool ExitCodeGiven { get; init; } = true;` on `FilterContext`. Only `dtk pipe` without `--exit-code` sets it
  to `false`. `FilterContext.Unknown` and every wrapped run keep `true`.
- The `⚠` status line is the `✗` line a failed run prints, with the glyph swapped and nothing else changed:
  `⚠ dotnet test: 12 failed, 9 passed (1 project, 0.05s)`. `MsBuildDiagnosticReport.StatusLine` does the same for
  `dtk pipe build` (`⚠ dotnet build: 22 errors, 0 warnings (…)`), and does not change.
- When the exit code is known to be 0 (a wrapped run, or `--exit-code 0`), only a summary's declared failed count
  overrules it. Failure-shaped and error-shaped lines alone change nothing there: a test may print one.
- `dtk pipe` still returns `--exit-code` as its own status, 0 when the option is absent. `--fail-on-empty`, the tracked
  `Success`, the tee log header and `IOutputFilter.Apply` are untouched.
- Not in this plan: an MTP all-skipped log without `--exit-code` keeps `✓ dotnet test: 0 passed, 1 skipped`; no other
  filter reads `ExitCodeGiven`; no installed instruction text changes (`SharedInstructionArtifacts`,
  `IntegrationInstructions`), since what they say stays true.
- A settings class may hold only `bool`, `int`, `string` and `string[]` options (`CommandSettingsAotGuardTests`). This
  plan uses `string?`, as `--tee <PATH>` does, so `AotParityTests` needs no new option type.
- No savings-baseline scenario and no `ExamplesBindingTests` block feeds a failing test log with exit code 0 (checked:
  every failing scenario and every failing example carries its exit code). Both must stay green **without**
  `update-baseline` and without editing an example. If either moves, stop and report it.
- Every parsed or printed number uses `CultureInfo.InvariantCulture`. Repo rules: `TreatWarningsAsErrors`, the Sonar
  parity rules (S3776 cognitive complexity, S107 parameter count), XML docs on new members as their neighbours have,
  file-scoped namespaces, `var`, LF line endings.
- Build and test with `dtk dotnet build DotnetTokenKiller.slnx` and `dtk dotnet test
  tests/DotnetTokenKiller.Application.Tests --filter "FullyQualifiedName~ClassName"`. Run the classes of
  `tests/DotnetTokenKiller.Cli.IntegrationTests` one at a time, with `--no-build` after a build. Check formatting with
  `dtk dotnet format DotnetTokenKiller.slnx --no-restore --verify-no-changes`.
- The hook rewrites `dotnet build` even in text sent through Bash, so write prose with Write/Edit, not `cat <<EOF`.
  Every commit message ends with the attribution line.

## Review Focus

1. **A passing log piped without `--exit-code`**, the commonest use (`dotnet test 2>&1 | dtk pipe test`), must be byte
   for byte today's output: the flag must not turn silence into a warning. Task 4:
   `Apply_ExitCodeNotGiven_NothingFailed_IsTodaysOutput`, whose rows include a build with warnings only.
2. **Test text shaped like a compiler error**, in a passing log without `--exit-code`, is not a build failure: it lacks
   MSBuild's `[project.csproj]` suffix. Task 4: `Apply_ExitCodeNotGiven_TestTextShapedLikeADiagnostic_StaysPassed`.
3. **A run that really exits 0 with failed tests** (Microsoft.Testing.Platform's `--ignore-exit-code 2`, a CI wrapper
   passing `--exit-code 0`) shows its failures under `⚠`, and dtk still exits 0. Task 2: the
   `dotnet_test_mtp_failures.txt` row of `Apply_ZeroExitOverAFailedSummary_ListsTheFailuresUnderAWarning`. Task 5:
   `PipeTest_ExplicitZeroOverAFailedSummary_WarnsAndExitsZeroAsync`.
4. **`--fail-on-empty` without `--exit-code`** on a log in which no test matched still exits 8 under a `✗` line. Task 5:
   `PipeTest_FailOnEmpty_WithoutExitCode_StillExitsEightAsync`.
5. **A localized failing log without `--exit-code`** keeps its `⚠ dotnet test: output is localized (fr) — …` line and
   never becomes `✓`. Task 4: `Apply_ExitCodeNotGiven_LocalizedFailingRun_KeepsTheLocalizedLine`.

---

### Task 1: Branch

- [ ] **Step 1:** `git switch fix/pipe-test-verdict`. `git log --oneline -1 --
  docs/superpowers/specs/2026-11-28-usefulness-follow-ups-design.md` shows the spec's commit.
- [ ] **Step 2:** If `git status --short docs/superpowers/plans/2026-11-28-pipe-test-verdict.md` prints the file as
  untracked, commit it alone: `git commit -m "docs: plan for the piped test verdict fix"`.

### Task 2: A summary that declares failures overrules a zero exit code

**Files:**
- Modify: `src/DotnetTokenKiller.Application/Filters/DotnetTestFilter.cs`: `FormatOutput` (its build-failure and
  failure branches), `FormatBuildFailure`, `FormatFailures`, and the `exitCode` doc of both `Apply` overloads.
- Test: `tests/DotnetTokenKiller.Application.Tests/Filters/DotnetTestFilterTests.cs`.

**Interfaces:**
- Produces, private to the filter:
  - `private static char? FailureGlyph(ParseState state, int exitCode)`: `'✗'` (`✗`) when `exitCode != 0`;
    `'⚠'` (`⚠`) when `exitCode == 0` and `state.TotalFailed > 0`; otherwise `null`, meaning "not a failed run".
    `TotalFailed` comes only from summaries (`ResolveTotals`), never from a failure header.
  - `private static string FormatFailures(ParseState state, string elapsed, char glyph, string? buildFailure = null,
    string warnings = "")` and `private static string FormatBuildFailure(ParseState state, MsBuildDiagnosticReport
    report, string elapsed, string warnings, char glyph)`: today's output with `glyph` where `✗` was.
- Produces, in the test class: `private static string WithWarningGlyph(string failedReport)`. It asserts that the last
  line of `failedReport` starts with `✗` and returns the report with that one character replaced by `⚠`.

- [ ] **Step 1: Write the failing tests.**
  - `Apply_ZeroExitOverAFailedSummary_ListsTheFailuresUnderAWarning(string fixtureName, int failingExitCode, string
    statusLine)`, a theory with three rows:
    `("dotnet_test_failures.txt", 1, "⚠ dotnet test: 2 failed, 41 passed (1 project, 0.23s)")`,
    `("dotnet_test_mtp_failures.txt", 2, "⚠ dotnet test: 1 failed, 2 passed (1 project, 0.33s)")`,
    `("dotnet_test_mtp_xunit3_failures.txt", 2, "⚠ dotnet test: 3 failed, 1 passed (1 project, 0.51s)")`.

    ```csharp
    var fixture = LoadFixture(fixtureName);

    var result = _sut.Apply(fixture, exitCode: 0);

    LastLine(result).Should().Be(statusLine);
    result.Should().Be(WithWarningGlyph(_sut.Apply(fixture, failingExitCode)));
    ```
  - `Apply_ZeroExitOverAFailedSummary_KeepsTheBuildFailureOfAFailedRun`: `dotnet_test_compile_errors_mixed.txt` with
    `exitCode: 0`. The result equals `WithWarningGlyph(_sut.Apply(fixture, exitCode: 1))`, and its last line matches
    `^⚠ dotnet test: 1 failed, 2 passed · 1 project did not build \(34 errors\) \(1 project, [^)]+\) · 1 build warning \(CS0219\)$`.
  - Rename `Apply_ZeroExitWithFailedSummary_NeverReportsZeroTestsFound` to
    `Apply_ZeroExitWithFailedSummary_ReportsTheFailuresNotZeroTests`. Its input stays; its expected output becomes
    `"FAILURES (2):\n⚠ dotnet test: 2 failed, 0 passed (1 project, 0.01s)\n"`. Rewrite its comment: the failure branch
    now returns before `FormatZeroTests`, whose `TotalFailed: 0` clause stays as a guard.
- [ ] **Step 2: Run them to verify they fail.** `--filter "FullyQualifiedName~DotnetTestFilterTests"`. Expected: the
  five new or changed cases fail with a `✓` status line. Everything else passes.
- [ ] **Step 3: Implement.** In `FormatOutput`, take `var glyph = FailureGlyph(state, exitCode);` once. The
  build-failure branch becomes "`glyph` is not null and `buildReport.ParsedErrorCount > 0`"; the failure branch becomes
  "`glyph` is not null and (`state.TotalFailed > 0 || state.Failures.Count > 0`)". Both pass the glyph on. No other
  branch changes: the later `exitCode != 0` checks, `FormatZeroTests`, `FormatMtpAllSkipped` and the passing line keep
  reading the exit code. Update the comments that call the exit code the sole verdict.
- [ ] **Step 4: Run the class, then the whole Application suite.** Expected: green. These three must pass unchanged,
  since they pin the known-zero guard: `Apply_ZeroExit_StrayFailureShapedLine_IsNotReportedAsFailure`,
  `Apply_CompileErrorsOnZeroExit_NeverReportABuildFailure`,
  `Apply_ZeroExitNoMatchLineWithParsedFailureHeaderAndNoSummary_ReturnsEmpty`. `SavingsBaselineTests` and
  `ExamplesBindingTests` pass with no file regenerated.
- [ ] **Step 5: Commit.** `git commit -m "fix: a test summary that declares failures overrules a zero exit code"`.

### Task 3: `dtk pipe` knows whether `--exit-code` was given

**Files:**
- Modify: `src/DotnetTokenKiller.Domain/Filters/FilterContext.cs`.
- Modify: `src/DotnetTokenKiller.Application/UseCases/PipeFilterUseCase.cs` (`RunAsync`, and the `FilterContext` it
  builds).
- Modify: `src/DotnetTokenKiller.Cli/Commands/Settings/PipeCommandSettings.cs`,
  `src/DotnetTokenKiller.Cli/Commands/PipeCommand.cs` (`RunAsync`).
- Test: create `tests/DotnetTokenKiller.Domain.Tests/FilterContextTests.cs`; modify
  `tests/DotnetTokenKiller.Application.Tests/UseCases/PipeFilterUseCaseTests.cs`,
  `tests/DotnetTokenKiller.Cli.IntegrationTests/Commands/PipeCommandTests.cs` and the snapshot
  `tests/DotnetTokenKiller.Cli.IntegrationTests/Snapshots/CliConfiguratorTests.Configure_PipeHelp_MatchesSnapshot.verified.txt`.

**Interfaces:**
- Produces: `public bool ExitCodeGiven { get; init; } = true;` on `FilterContext`. Its summary says that it is false
  only for piped text whose producer's exit code was not passed, and that the exit code a filter receives is then 0.
- Produces: `public async Task<int> RunAsync(IOutputFilter filter, string commandSlug, int? exitCode, OutputOptions
  options, TestOptions? test = null, CancellationToken cancellationToken = default)` on `PipeFilterUseCase`. With
  `null`, the filter receives 0, the context carries `ExitCodeGiven = false`, and the method returns 0. With a value,
  today's behaviour and `ExitCodeGiven = true`. Existing callers that pass an `int` compile unchanged.
- Produces, on `PipeCommandSettings`: `[CommandOption("--exit-code <CODE>")] [Description("Exit code of the command
  that produced the output")] public string? ExitCode { get; init; }`, with no `[DefaultValue]`, and `public bool
  TryGetExitCode(out int? exitCode)`: `true` with `null` when the option is absent, `true` with the value when the text
  parses as an `int` (`NumberStyles.Integer`, invariant culture), otherwise `false`.
- Decision: the option is read as text because Spectre leaves a `string?` option `null` when absent (as `--tee`), a
  nullable `int` is outside the AOT-proven member types, and scanning the raw arguments would repeat Spectre's parsing
  (`--exit-code=1`, `--exit-code:1`).

- [ ] **Step 1: Write the failing tests.**
  - `FilterContextTests.Unknown_SaysTheExitCodeWasGiven`: `FilterContext.Unknown.ExitCodeGiven.Should().BeTrue();`
  - `PipeFilterUseCaseTests.RunAsync_WithoutAnExitCode_TellsTheFilterItWasNotGivenAndReturnsZero`:

    ```csharp
    var filter = Substitute.For<IContextualOutputFilter>();
    filter.Apply(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<FilterContext>()).Returns(new FilterResult("filtered"));

    var exitCode = await Create("raw").RunAsync(filter, "test", null, new OutputOptions());

    exitCode.Should().Be(0);
    filter.Received(1).Apply("raw", 0, Arg.Is<FilterContext>(c => !c.ExitCodeGiven));
    ```
  - `PipeFilterUseCaseTests.RunAsync_WithAnExitCode_TellsTheFilterItWasGiven(int given)`, rows `0` and `1`: the filter
    receives `given` and a context with `ExitCodeGiven` true, and the method returns `given`.
  - In `PipeCommandTests`, give `RecordingFilter` two more properties set by its contextual `Apply`:
    `public FilterContext? SeenContext` and `public int? SeenExitCode`. Then:
    - `Pipe_WithoutExitCode_TellsTheFilterTheCodeWasNotGivenAsync`: settings `{ Subcommand = ["test"] }`. The command
      returns 0, `SeenExitCode` is 0, `SeenContext!.ExitCodeGiven` is false.
    - `Pipe_WithExitCode_PassesItAsGivenAsync(string text, int expected)`, rows `("0", 0)`, `("1", 1)`, `("2", 2)`:
      settings `{ Subcommand = ["test"], ExitCode = text }`. The command returns `expected`, `SeenExitCode` is
      `expected`, `SeenContext!.ExitCodeGiven` is true.
    - `Pipe_NonNumericExitCode_IsUsageErrorAsync(string text)`, rows `"abc"`, `""`, `"1.5"`: the command returns
      `ExitCodes.UsageError`, `console.Output` contains `--exit-code needs a number`, and `SeenContext` is null.
- [ ] **Step 2: Run them to verify they fail.** They do not compile until the members exist; that is the failure.
- [ ] **Step 3: Implement.** Add the property. In `PipeFilterUseCase.RunAsync`, pass `exitCode ?? 0` to the request and
  set `ExitCodeGiven = exitCode.HasValue` on the context it already builds. In `PipeCommand.RunAsync`, after the
  test-option check and before the filter is resolved, a failed `TryGetExitCode` prints
  `console.MarkupLine("[red]dtk:[/] --exit-code needs a number")` and returns `ExitCodes.UsageError`. Rewrite the
  remarks on `PipeCommandSettings.ExitCode`: an absent option is no longer "assumed success".
- [ ] **Step 4: Update the help snapshot.** Run `--filter "FullyQualifiedName~CliConfiguratorTests"`. The received file
  must differ from the verified one in the `--exit-code` row only: the option reads `--exit-code <CODE>`, its DEFAULT
  cell is empty, its description has no `(default 0)`. Replace the verified file with it.
- [ ] **Step 5: Run the tests.** `FilterContextTests`, `PipeFilterUseCaseTests`, then `PipeCommandTests`,
  `CliConfiguratorTests`, `CommandSettingsAotGuardTests` and `PipeIntegrationTests` one class at a time. Expected:
  green; `Pipe_DefaultsExitCodeToZeroAsync` and every `"--exit-code", "1"` case pass unchanged.
- [ ] **Step 6: Commit.** `git commit -m "feat: dtk pipe tells the filter when no exit code was given"`.

### Task 4: Without an exit code, the test filter reports what a failed run would

**Files:**
- Modify: `src/DotnetTokenKiller.Application/Filters/DotnetTestFilter.cs`: `Apply(string, int, FilterContext)`,
  `FormatOutput`, `FailureGlyph`.
- Test: `tests/DotnetTokenKiller.Application.Tests/Filters/DotnetTestFilterTests.cs`.

**Interfaces:**
- Consumes: `FilterContext.ExitCodeGiven` (Task 3); `FailureGlyph`, `WithWarningGlyph` (Task 2).
- Produces, private to the filter: `private static char? FailureGlyph(ParseState state, int exitCode, bool
  exitCodeGiven)`, replacing Task 2's overload: `✗` when `exitCode != 0`; `⚠` when `exitCode == 0` and
  (`state.TotalFailed > 0` or `!exitCodeGiven`); otherwise `null`. `FormatOutput` gains a `bool exitCodeGiven`
  parameter, filled from `context.ExitCodeGiven`.
- Produces, in the test class: `private static FilterContext NoExitCode { get; } = new() { ExitCodeGiven = false };`

- [ ] **Step 1: Write the failing tests.** Each calls `_sut.Apply(input, exitCode: 0, NoExitCode).Output` unless it says
  otherwise.
  - `Apply_ExitCodeNotGiven_CompileErrorsBesideAPassingProject_WarnsThatAProjectDidNotBuild`:
    `dotnet_test_compile_errors_mixed_passing.txt`. The result equals `WithWarningGlyph(_sut.Apply(fixture, exitCode:
    1))`, contains `Broken.Tests/ConversionTests.cs (9 errors)`, has no `FAILURES`, and its last line matches
    `^⚠ dotnet test: 0 failed, 3 passed · 1 project did not build \(34 errors\) \(1 project, [^)]+\) · 1 build warning \(CS0219\)$`.
  - `Apply_KnownZeroExit_CompileErrorsBesideAPassingProject_IsTodaysPassingLine`: the same fixture through
    `_sut.Apply(fixture, exitCode: 0)`. Its last line matches
    `^✓ dotnet test: 3 passed \(1 project, [^)]+\) · 1 build warning \(CS0219\)$`. It passes before Step 3 and must
    still pass after.
  - `Apply_ExitCodeNotGiven_CompileErrorsAlone_WarnsInsteadOfReturningNothing`: `dotnet_test_compile_errors.txt`. The
    last line is `⚠ dotnet test: 1 project did not build (34 errors) · 1 build warning (CS0219)`.
  - `Apply_ExitCodeNotGiven_FailureHeadersWithoutASummary_AreReported`: the input is
    `"  Failed MyTests.T1 [5 ms]\n  Error Message:\n   boom\n"`. The output is
    `"FAILURES (1):\n  MyTests.T1 [5 ms]\n    boom\n⚠ dotnet test: 1 failed, 0 passed\n"`.
  - `Apply_ExitCodeNotGiven_NothingFailed_IsTodaysOutput(string fixtureName)`, rows `dotnet_test_all_pass.txt`,
    `dotnet_test_pass_with_warnings.txt`, `dotnet_test_mtp_all_pass.txt`, `dotnet_test_zero.txt`,
    `dotnet_test_list_tests.txt`: `_sut.Apply(fixture, exitCode: 0, NoExitCode).Should().Be(_sut.Apply(fixture,
    exitCode: 0, FilterContext.Unknown));`, comparing the whole `FilterResult`.
  - `Apply_ExitCodeNotGiven_TestTextShapedLikeADiagnostic_StaysPassed`: the input is
    `"/src/A.cs(1,1): error CS1002: ; expected\nPassed!  - Failed:     0, Passed:     3, Skipped:     0, Total:     3, Duration: 10 ms - T.dll (net10.0)\n"`.
    The output is `"✓ dotnet test: 3 passed (1 project, 0.01s)\n"`.
  - `Apply_ExitCodeNotGiven_LocalizedFailingRun_KeepsTheLocalizedLine`: `dotnet_test_localized_fr_fail.txt`. The last
    line is `⚠ dotnet test: output is localized (fr) — run it through dtk dotnet test, or set DOTNET_CLI_UI_LANGUAGE=en`.
- [ ] **Step 2: Run them to verify they fail.** `--filter "FullyQualifiedName~DotnetTestFilterTests"`. Expected: the
  three compile-error and failure-header cases without an exit code fail (`✓`, or an empty output). The other new
  cases already pass and guard Step 3.
- [ ] **Step 3: Implement.** Thread `context.ExitCodeGiven` from `Apply` into `FormatOutput` and into `FailureGlyph`,
  whose third condition is the only new logic. The two branches of Task 2 do not change. If S3776 or S107 fires on
  `FormatOutput`, move the two failed-run branches into one private method that returns `FilterResult?`.
- [ ] **Step 4: Run the class, then the whole Application suite.** Expected: green, with the three known-zero tests
  named in Task 2, Step 4 still unchanged, and `SavingsBaselineTests` and `ExamplesBindingTests` untouched.
- [ ] **Step 5: Commit.** `git commit -m "fix: a piped test log with no exit code reports its failures and build
  errors"`.

### Task 5: End to end, docs, changelog

**Files:**
- Test: `tests/DotnetTokenKiller.Cli.IntegrationTests/PipeIntegrationTests.cs`,
  `tests/DotnetTokenKiller.Cli.IntegrationTests/Aot/ParityCases.cs` (the `pipe-test` case).
- Docs: `README.md` ("Filtering output dtk did not produce"), `docs/articles/usage.md` (the `dtk pipe` section),
  `CHANGELOG.md` (`[Unreleased]`, `### Fixed`).

**Interfaces:**
- Consumes: the fixtures the CLI test project copies to `Fixtures/` beside its binaries, read as the existing cases do:
  `File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", name))`; and
  `IntegrationTestHelper.RunDtkWithStdinAsync(log, args)`, which returns `(Output, ExitCode, DbPath)`.

- [ ] **Step 1: Write the integration tests**, each `[Fact(Timeout = IntegrationTestHelper.DefaultTimeoutMs)]`, reading
  the last line as `output.ReplaceLineEndings("\n").TrimEnd().Split('\n')[^1]`.
  - `PipeTest_FailedRunWithoutExitCode_ListsTheFailuresUnderAWarningAsync`: `dotnet_test_failures.txt`, arguments
    `"pipe", "test"`. The exit code is 0, the output contains `FAILURES (2):` and no `✓`, and the last line is
    `⚠ dotnet test: 2 failed, 41 passed (1 project, 0.23s)`.
  - `PipeTest_BuildFailedWithoutExitCode_WarnsThatAProjectDidNotBuildAsync`:
    `dotnet_test_compile_errors_mixed_passing.txt`, arguments `"pipe", "test"`. The exit code is 0 and the last line
    starts with `⚠ dotnet test: 0 failed, 3 passed · 1 project did not build (34 errors)`.
  - `PipeTest_ExplicitZeroOverAFailedSummary_WarnsAndExitsZeroAsync`: `dotnet_test_failures.txt`, arguments `"pipe",
    "test", "--exit-code", "0"`. Same last line as the first case, exit code 0.
  - `PipeTest_ExplicitZero_CompileErrorLinesAlone_StayPassedAsync`: `dotnet_test_compile_errors_mixed_passing.txt`,
    arguments `"pipe", "test", "--exit-code", "0"`. The last line starts with `✓ dotnet test: 3 passed`.
  - `PipeTest_FailOnEmpty_WithoutExitCode_StillExitsEightAsync`: `dotnet_test_zero.txt`, arguments `"pipe", "test",
    "--fail-on-empty"`. The exit code is 8 and the last line starts with `✗`.
  - `Pipe_NonNumericExitCode_IsUsageErrorAsync`: any input, arguments `"pipe", "test", "--exit-code", "abc"`. The exit
    code is `ExitCodes.UsageError` and the output contains `--exit-code needs a number`.
- [ ] **Step 2: Add two steps to the `pipe-test` parity case**, after its existing ones: `new ParityStep(["pipe",
  "test"], "dotnet_test_failures.txt")` and `new ParityStep(["pipe", "test"],
  "dotnet_test_compile_errors_mixed_passing.txt")`. They run only where `DTK_AOT_BINARY` is set (CI).
- [ ] **Step 3: Build, then run `PipeIntegrationTests`.** Expected: green, since Tasks 2 to 4 are in. A red case here is
  a wiring fault in Task 3; fix it there.
- [ ] **Step 4: Docs.** In both code blocks, replace the comment of the convenient form with: `# Convenient form. Bash
  cannot give a pipeline's right-hand side its predecessor's status, so` / `# without --exit-code a clean log reads as
  success.` After the block's closing paragraph in `usage.md`, and after "still fails." in the README, add: without
  `--exit-code`, `dtk pipe test` never prints `✓` over a log whose summary declares failed tests or that shows a project
  that did not compile; it lists them and ends with `⚠ dotnet test: 12 failed, 9 passed (…)`. `dtk pipe` still exits 0
  then; `--exit-code $?` gives `✗` and a failing status. A summary that declares failed tests overrules `--exit-code 0`
  too.
- [ ] **Step 5: CHANGELOG.** Add under `### Fixed`: `dtk pipe test` without `--exit-code` printed `✓ dotnet test: 9
  passed` for a log whose summary said `Failed: 12`, and for one in which a project did not compile, because an absent
  exit code was read as a known 0. It now lists the failures or the build errors and ends with `⚠ dotnet test: 12
  failed, 9 passed (…)`. A summary that declares failed tests also overrules an explicit `--exit-code 0` (and a wrapped
  run that exits 0, as under Microsoft.Testing.Platform's `--ignore-exit-code`). `dtk pipe` still exits with the code it
  was given, 0 when absent. A non-numeric `--exit-code` is now `dtk: --exit-code needs a number`.
- [ ] **Step 6: Full verification.** `dtk dotnet build DotnetTokenKiller.slnx`; the whole
  `tests/DotnetTokenKiller.Application.Tests`, `tests/DotnetTokenKiller.Domain.Tests` and
  `tests/DotnetTokenKiller.Infrastructure.Tests`; of the CLI project, `PipeIntegrationTests`, `PipeCommandTests`,
  `LogIntegrationTests`, `CliConfiguratorTests` and `CommandSettingsAotGuardTests`, one class at a time; the format
  check. Expected: green, `git status` shows no change to
  `benchmarks/DotnetTokenKiller.Benchmarks.Corpus/Baselines/savings-baseline.json` or to `samples/examples/`.
- [ ] **Step 7: Commit.** `git commit -m "test, docs: the piped test verdict end to end"`.
