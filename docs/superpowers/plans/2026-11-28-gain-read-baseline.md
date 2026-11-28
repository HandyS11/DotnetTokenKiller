# `gain` Read Baseline Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `dtk gain` leads with what the reader of each run would have received without dtk (its last N lines under
`--max-lines N`, otherwise the raw output up to 8,000 tokens), keeps the raw total as a second line, and shows the
median run.

**Architecture:** Every tracked run records one more figure, `BaselineTokens`, computed in the one place that builds
a `CommandRecord` for a filtered run (`FilteredOutputPipeline.TrackIfEnabledAsync`) and in the passthrough's
`TrackAsync`. It travels through the journal (`PendingRecord`) into a nullable `baseline_tokens` column. The summary
query sums it, estimating rows that have none, and adds two medians; `GainDashboardRenderer`, `--json` and
`--export csv` show it. No filter output changes.

**Tech Stack:** C# / .NET 10, Microsoft.Data.Sqlite, System.Text.Json source generation, Spectre.Console, xUnit v3 +
FluentAssertions + NSubstitute.

**Spec:** `docs/superpowers/specs/2026-11-28-usefulness-follow-ups-design.md`, item 4 ("`dtk gain` reports what
would have been read") and its part of *Docs* and *Verification*. Branch: `feat/gain-read-baseline`, off `develop`
once `fix/pipe-test-verdict` and `feat/log-filtered-and-capped-failures` are merged.

## Global Constraints

- The rule, verbatim from the spec: under `--max-lines N` (N > 0) the baseline is the token count of the last N lines
  of the ANSI-stripped raw output; otherwise the raw tokens, at most the reader limit of **8,000** tokens. A
  passthrough run's baseline is its input. A baseline never exceeds the raw tokens.
- A row whose `baseline_tokens` is `NULL` is reported as `min(input_tokens, 8000)` and counted as estimated.
- Existing fields keep their meaning: `input_tokens`, `output_tokens`, `saved_tokens`, `savings_percentage`, and the
  JSON's `TotalInputTokens`, `TotalOutputTokens`, `TotalSavedTokens`, `AverageSavingsPercentage` stay raw-based.
- Tracking stays additive. A released dtk (0.13.0, 0.14.0) sharing the database and its `.pending/` journal must
  still record, fold and report. `baseline_tokens` is nullable with no default; `PendingRecord.CurrentVersion` stays
  1 (no reader branches on it).
- `dtk gain --coverage` does not change: it ranks by raw tokens.
- This plan changes no filter output. If `SavingsBaselineTests` or `ExamplesBindingTests` fail, something else moved.
- Every printed number uses `CultureInfo.InvariantCulture`. Repo rules: `TreatWarningsAsErrors`, the Sonar parity
  rules (S107: do not add constructor parameters, use `init` properties), XML doc comments on every public member
  (`GenerateDocumentationFile`), `IsAotCompatible`, file-scoped namespaces, `var`, `_camelCase`, LF line endings.
- Build, test and format with `dtk dotnet build DotnetTokenKiller.slnx`, `dtk dotnet test <test project> --filter
  "FullyQualifiedName~ClassName"`, and `dtk dotnet format DotnetTokenKiller.slnx --no-restore --verify-no-changes`.
  Run `tests/DotnetTokenKiller.Cli.IntegrationTests` one class at a time.
- The hook rewrites `dotnet build` even in text sent through Bash, so write prose with Write/Edit, not `cat <<EOF`.

## Decisions this plan makes (the spec left them to the builder)

- The reader limit is a constant, `ReadBaseline.ReaderLimitTokens`, not a configuration key.
- "Last N lines" is what `tail -n N` prints: a suffix of the text, blank lines counted, a final newline not starting
  a line. `RawTail.Last` is not reused: it drops blank lines.
- All three filtered outcomes (`Filtered`, `RawTailFallback`, `FilterFaulted`) use the same rule: it depends only on
  the raw output and the cap. `stripped` is in memory on both the streaming-counter path and the plain one.
- The median is the value at zero-based index `count / 2` of the ascending order (the upper middle for an even
  count), 0 when nothing matches, taken independently for `input_tokens` and `output_tokens` over exactly the rows
  the summary counts.
- A percentage is omitted (`null`) when the baseline is 0 or the saving is negative.
- The table's `Avg%` column becomes `Saved%`: the row's net saving over its baseline. The headers `Without Tool` and
  `Used by Tool` stay.
- The estimate line reads `Read without dtk is estimated for {n} of {total} runs: they have no recorded baseline.`
- JSON: `TotalBaselineTokens`, `EstimatedBaselineRuns`, `MedianInputTokens`, `MedianOutputTokens`, `ReadSavedTokens`,
  `ReadSavingsPercentage` on the summary; `TotalBaselineTokens`, `ReadSavedTokens`, `ReadSavingsPercentage` on each
  command detail. CSV: one column, `baseline_tokens`, appended last; empty when the row has none.

## Review Focus

1. **Raw output that is not tidy lines**: blank lines, CRLF, no final newline, fewer lines than the cap. The
   baseline must be what `tail -n N` would have shown. Task 2: `LastLines_ReturnsWhatTailWouldPrint` (theory).
2. **A silent command** (`dotnet format` with nothing to format: raw output empty, dtk prints a verdict line). The
   baseline is 0, the saving is negative, and nothing divides by zero. Task 3:
   `ProcessAsync_EmptyRaw_RecordsZeroBaseline`; Task 6: `Render_NegativeTotal_ShowsTheNumberAndNoPercentage`.
3. **A window with no recorded baseline at all**, which is every user on the day they upgrade. Task 5:
   `GetSummaryAsync_RowsWithoutBaseline_AreEstimatedAtTheReaderLimitAsync`; Task 6:
   `ExecuteAsync_DatabaseWrittenBeforeTheBaseline_ReportsWithTheEstimateLineAsync`.
4. **A database shared with an older dtk**: its eleven-column `INSERT` on the migrated table, and a journal file
   from this version folded by a reader that does not know the field. Task 4:
   `OlderInsertWithoutTheBaselineColumn_WorksOnAMigratedDatabaseAsync`,
   `FoldAsync_FileWithAnUnknownField_FoldsTheRecord`, and the manual check in Step 6.
5. **An empty report** (new install, or `--command` matching nothing): medians are 0, `--json` stays parseable, no
   estimate line. Task 5: `GetSummaryAsync_EmptyDatabase_HasZeroMediansAndNoEstimateAsync`; Task 6:
   `ExecuteAsync_JsonMode_NoData_CarriesZeroedReadFields`.

---

### Task 1: Branch

- [ ] **Step 1:** `git checkout develop && git pull --ff-only && git checkout -b feat/gain-read-baseline`.
- [ ] **Step 2:** Check that the spec and this plan are on `develop`. If the plan is not, take it from the branch
  that holds it (`git checkout <branch> -- docs/superpowers/plans/2026-11-28-gain-read-baseline.md`) and commit it
  with `docs: the gain read baseline's plan`.

### Task 2: The rule's building blocks

**Files:**
- Create: `src/DotnetTokenKiller.Domain/Tracking/ReadBaseline.cs`
- Modify: `src/DotnetTokenKiller.Domain/Tracking/CommandRecord.cs`,
  `src/DotnetTokenKiller.Application/Helpers/RawTail.cs`
- Test: `tests/DotnetTokenKiller.Domain.Tests/ReadBaselineTests.cs` (new),
  `tests/DotnetTokenKiller.Application.Tests/Helpers/RawTailTests.cs`

**Interfaces:**
- Produces:
  - `public static class ReadBaseline` with `public const int ReaderLimitTokens = 8000;`,
    `public static int Uncapped(int rawTokens)` (`min(rawTokens, ReaderLimitTokens)`), and
    `public static double? SavedPercentage(long baselineTokens, long readTokens)` (`null` when `baselineTokens <= 0`
    or `readTokens > baselineTokens`, else `(baselineTokens - readTokens) * 100.0 / baselineTokens`).
  - `public int? BaselineTokens { get; init; }` on `CommandRecord` (`null`: no baseline recorded).
  - `public static string LastLines(string text, int lines)` on `RawTail`: the suffix of `text` that starts at its
    `lines`-th last line. It throws `ArgumentOutOfRangeException` for `lines <= 0`.

- [ ] **Step 1: Write the failing tests.**
  - `ReadBaselineTests`: `Uncapped_BelowTheLimit_IsTheRawCount` (`319` → `319`),
    `Uncapped_AboveTheLimit_IsTheLimit` (`3_118_660` → `8000`), `Uncapped_AtTheLimit_IsTheLimit` (`8000` → `8000`),
    `SavedPercentage_IsTheNetSavingOverTheBaseline` (`(1600, 400)` → `75.0`),
    `SavedPercentage_NothingSaved_IsZero` (`(400, 400)` → `0.0`), and the theory
    `SavedPercentage_NoBaselineOrALoss_IsNull` with `(0, 0)`, `(0, 10)`, `(100, 130)`.
  - `RawTailTests`, a theory `LastLines_ReturnsWhatTailWouldPrint`:

    ```csharp
    [InlineData("a\nb\nc\n", 2, "b\nc\n")]
    [InlineData("a\nb\nc", 2, "b\nc")]          // no final newline
    [InlineData("a\n\n\nd\n", 3, "\n\nd\n")]     // blank lines count
    [InlineData("a\r\nb\r\n", 1, "b\r\n")]       // CRLF is kept as it is
    [InlineData("one\n", 5, "one\n")]            // fewer lines than asked
    [InlineData("", 3, "")]
    ```

    and `LastLines_ZeroOrNegative_Throws` for `0` and `-1`.
- [ ] **Step 2: Run them.** `dtk dotnet test tests/DotnetTokenKiller.Domain.Tests --filter
  "FullyQualifiedName~ReadBaselineTests"` and `dtk dotnet test tests/DotnetTokenKiller.Application.Tests --filter
  "FullyQualifiedName~RawTailTests"`. Expected: compile errors (`ReadBaseline`, `LastLines` do not exist).
- [ ] **Step 3: Implement** the three members above. `LastLines` scans backwards for `'\n'` and returns
  `text[start..]`, so the result is always a suffix of the input and nothing is split or re-joined.
- [ ] **Step 4: Run the same two commands.** Expected: PASS.
- [ ] **Step 5: Commit.** `git commit -m "feat: the read baseline's rule and a tail of the raw output"`.

### Task 3: Every tracked run records its baseline

**Files:**
- Modify: `src/DotnetTokenKiller.Application/UseCases/FilteredOutputPipeline.cs` (`TrackIfEnabledAsync`),
  `src/DotnetTokenKiller.Application/UseCases/PassthroughRunUseCase.cs` (`TrackAsync`)
- Test: `tests/DotnetTokenKiller.Application.Tests/UseCases/FilteredOutputPipelineTests.cs`,
  `tests/DotnetTokenKiller.Application.Tests/UseCases/PassthroughRunUseCaseTests.cs`

**Interfaces:**
- Consumes: `ReadBaseline.Uncapped`, `RawTail.LastLines`, `CommandRecord.BaselineTokens` (Task 2).
- Produces: every `CommandRecord` the application layer builds has a non-null `BaselineTokens`. In
  `TrackIfEnabledAsync`, where `inputTokens`, `stripped` and `request.Options.MaxLines` are already at hand:
  `MaxLines > 0` gives `Math.Min(inputTokens, TokenEstimator.Estimate(RawTail.LastLines(stripped, MaxLines),
  tokenizer))` (an empty `stripped` gives 0 without calling `LastLines`); otherwise `ReadBaseline.Uncapped(
  inputTokens)`. `FilteredRunUseCase`, `PipeFilterUseCase` and `dtk log --filtered` all reach this method, so none of
  them changes. In `PassthroughRunUseCase.TrackAsync`, `BaselineTokens = tokens`.

- [ ] **Step 1: Write the failing tests** in `FilteredOutputPipelineTests`, each asserting on the recorded
  `CommandRecord` with `_tracker.Received(1).RecordAsync(Arg.Is<CommandRecord>(…), Arg.Any<CancellationToken>())`:
  - `ProcessAsync_NoCap_RecordsTheRawTokensAsTheBaseline`: default request; `r.BaselineTokens == r.InputTokens`.
  - `ProcessAsync_NoCap_LargeRaw_ClampsTheBaselineAtTheReaderLimit`: raw is
    `string.Concat(Enumerable.Repeat("App.cs(1,1): error CS0029: Cannot convert type 'string' to 'int'\n", 2000))`;
    `r.InputTokens > 8000 && r.BaselineTokens == 8000`.
  - `ProcessAsync_MaxLines_RecordsTheTokensOfTheRawTail`: raw `"l1\nl2\nl3\nl4\nl5\nl6\nl7\nl8\nl9\nl10\n"`,
    `new OutputOptions(MaxLines: 3)`, filter returns `"filtered\n✓ ok\n"`;
    `r.BaselineTokens == TokenEstimator.Estimate("l8\nl9\nl10\n")`.
  - `ProcessAsync_MaxLines_LargerThanTheOutput_BaselineIsTheWholeRaw`: same raw, `MaxLines: 50`;
    `r.BaselineTokens == r.InputTokens`.
  - `ProcessAsync_Baseline_NeverExceedsTheRawTokens`: the same ten-line raw with `MaxLines: 5` and
    `InputTokenCounter = new ChunkedTokenCounter(TokenizerModel.Cl100kBase, ChunkedTokenCounter.DefaultMinChunkChars,
    (_, _) => 1)` (appended and finished as `ProcessAsync_RecordsTheCountersTotalWhenPresent` does);
    `r.BaselineTokens == r.InputTokens && r.InputTokens < TokenEstimator.Estimate("l6\nl7\nl8\nl9\nl10\n")`.
  - `ProcessAsync_EmptyRaw_RecordsZeroBaseline`: raw `""` with `MaxLines: 6`, filter returns
    `"✓ dotnet format (nothing to format)\n"`; `r.BaselineTokens == 0`.
  - `ProcessAsync_RawTailFallback_RecordsTheBaselineByTheSameRule`: filter returns `""`, exit code 1, `MaxLines: 2`,
    raw `"a\nb\nc\n"`; `r.Outcome == RunOutcome.RawTailFallback &&
    r.BaselineTokens == TokenEstimator.Estimate("b\nc\n")`.

  And in `PassthroughRunUseCaseTests`, beside the tests they extend:
  `RunAsync_MeasurableSubcommand_RecordsItsInputAsTheBaseline` (`r.InputTokens > 0 && r.BaselineTokens ==
  r.InputTokens`) and `RunAsync_NonMeasurableSubcommand_RecordsAZeroBaseline` (`r.BaselineTokens == 0`).
- [ ] **Step 2: Run them.** `dtk dotnet test tests/DotnetTokenKiller.Application.Tests --filter
  "FullyQualifiedName~FilteredOutputPipelineTests|FullyQualifiedName~PassthroughRunUseCaseTests"`. Expected: the
  nine new tests FAIL (`BaselineTokens` is null).
- [ ] **Step 3: Implement** as the Interfaces block says. Keep `SavedTokens` and `SavingsPercentage` as they are.
- [ ] **Step 4: Run the same command.** Expected: PASS, the existing tests included.
- [ ] **Step 5: Commit.** `git commit -m "feat: record what a reader would have received from each run"`.

### Task 4: The baseline is stored, and older versions still work

**Files:**
- Modify: `src/DotnetTokenKiller.Infrastructure/Tracking/PendingRecord.cs` (`From`, `ToCommandRecord`),
  `SqliteSchemaMigrator.cs` (`InitializeSchemaAsync`), `SqliteTracker.cs` (`InsertAsync`, `GetHistoryAsync`),
  `SqliteQueryReader.cs` (`ReadHistoryAsync`)
- Test: `tests/DotnetTokenKiller.Infrastructure.Tests/Tracking/SqliteTrackerTests.cs`,
  `PendingRecordJournalTests.cs`, `SqliteTrackerJournalTests.cs`

**Interfaces:**
- Consumes: `CommandRecord.BaselineTokens`.
- Produces: `public int? BaselineTokens { get; init; }` on `PendingRecord`; the column `baseline_tokens INTEGER`,
  last in `CREATE TABLE commands` and added to older files with `EnsureColumnAsync("baseline_tokens", "INTEGER",
  ct)`; `InsertAsync` writes it (`DBNull.Value` for null); `GetHistoryAsync` selects it as its twelfth column and
  `ReadHistoryAsync` reads it (`IsDBNull(11) ? null : GetInt32(11)`).

How a released dtk behaves on the shared files, read from `v0.13.0` (its tracking code is byte for byte `develop`'s)
and checked on 2026-11-28 with a scratch database: its `INSERT` names eleven columns, so the new column gets `NULL`;
its `SELECT`s name their columns, so the extra one is ignored; its journal reader
(`PendingRecordJsonContext`, default unmapped-member handling) skips the unknown `BaselineTokens` field and folds the
record without it. So a row an older dtk folds has no baseline: accepted by the spec, and reported as estimated.

- [ ] **Step 1: Write the failing tests.**
  - `PendingRecordJournalTests.MakeRecord` gains `BaselineTokens = 120`. That makes
    `WriteAsync_CreatesOneFileThatRoundTripsTheRecord` and
    `SqliteTrackerJournalTests.GetHistoryAsync_ReturnsFoldedRecordsWithEveryField` (both `BeEquivalentTo(record)`)
    cover the field through the journal and the fold.
  - `PendingRecordJournalTests.FoldAsync_FileWithoutBaselineTokens_FoldsWithANullBaseline`: write by hand the file a
    0.13.0 dtk writes (the eleven existing properties, no `BaselineTokens`); the committed record has
    `BaselineTokens == null` and the fold outcome reports no skipped file.
  - `PendingRecordJournalTests.FoldAsync_FileWithAnUnknownField_FoldsTheRecord`: the same file with
    `"FutureField":1` added; one record is committed, none skipped. This pins the tolerance an older reader relies on.
  - `SqliteTrackerTests.RecordAsync_RoundTripsBaselineTokensAsync` (`:memory:`; a record with `BaselineTokens = 42`
    reads back `42`, one without reads back `null`). Extend `MakeRecord` with `int? baselineTokens = null`.
  - `SqliteTrackerTests.LegacyDbWithoutBaselineColumn_IsMigrated_AndOldRowsReadNullAsync`: a file database created by
    hand with the twelve columns `develop` has today (`id` to `source`) and one row; a `SqliteTracker` on it records
    a row with `BaselineTokens = 42`; `GetHistoryAsync` returns both, newest first: `42`, then `null`.
  - `SqliteTrackerTests.OlderInsertWithoutTheBaselineColumn_WorksOnAMigratedDatabaseAsync`: after a `SqliteTracker`
    has initialized a file database, a separate `SqliteConnection` runs the eleven-column `INSERT` copied verbatim
    from `v0.13.0`'s `SqliteTracker.InsertAsync`; it does not throw, and the row reads back with
    `BaselineTokens == null`. Follow `LegacyDbWithoutSourceColumn_IsMigrated_AndReadsAsRunAsync` for the temp
    directory and `SqliteConnection.ClearAllPools()`.
- [ ] **Step 2: Run them.** `dtk dotnet test tests/DotnetTokenKiller.Infrastructure.Tests --filter
  "FullyQualifiedName~Tracking"`. Expected: the round-trip and migration tests FAIL; the unknown-field test may
  already pass (it documents existing behaviour).
- [ ] **Step 3: Implement** the four changes in the Interfaces block.
- [ ] **Step 4: Run the same command.** Expected: PASS.
- [ ] **Step 5: Build** with `dtk dotnet build DotnetTokenKiller.slnx`. Expected: `0 errors, 0 warnings`.
- [ ] **Step 6: Check the mix with a released dtk by hand.** `OLD` is any released dtk older than this branch whose
  `--version` you have read: `/usr/local/bin/dtk` (0.13.0 on 2026-11-28) or the repository's local tool. `NEW` is
  `src/DotnetTokenKiller.Cli/bin/Debug/net10.0/dtk`. Put the commands in a script file, with `DTK_DB_PATH` and
  `DTK_TEE_DIR` pointing into a fresh scratch directory, and `IN` standing for
  `printf 'Build succeeded.\n    0 Warning(s)\n    0 Error(s)\n'`:
  1. `IN | $OLD pipe build; $OLD gain --export csv` prints the header and 1 row (the old schema).
  2. `IN | $NEW pipe build --max-lines 2; $NEW gain --export csv` prints 2 rows; `NEW` migrated the file.
  3. `IN | $OLD pipe build; $OLD gain` exits 0 and prints `Total commands:    3`.
  4. `IN | $NEW pipe build; $OLD gain` prints `Total commands:    4`: `OLD` folded a journal file carrying
     `BaselineTokens`.
  5. `sqlite3` or a Python one-liner on the file: `SELECT COUNT(*), COUNT(baseline_tokens) FROM commands` gives
     `4|1`. Only the row `NEW` folded itself kept its baseline; that is the accepted limit.

  If any step differs, stop and report it: the storage design is wrong, not the check.
- [ ] **Step 7: Commit.** `git commit -m "feat: store each run's read baseline"`.

### Task 5: The summary sums baselines and finds the typical run

**Files:**
- Modify: `src/DotnetTokenKiller.Domain/Tracking/GainSummary.cs`, `CommandGainDetail.cs`,
  `src/DotnetTokenKiller.Infrastructure/Tracking/SqliteTracker.cs` (`GetSummaryAsync`), `SqliteQueryReader.cs`
  (`ReadSummaryAsync`)
- Test: `tests/DotnetTokenKiller.Domain.Tests/GainSummaryTests.cs`, `CommandGainDetailTests.cs`,
  `tests/DotnetTokenKiller.Infrastructure.Tests/Tracking/SqliteTrackerTests.cs`

**Interfaces:**
- Consumes: `ReadBaseline.ReaderLimitTokens`, `ReadBaseline.SavedPercentage`, the `baseline_tokens` column.
- Produces, as `init` properties and computed properties beside the positional parameters (existing constructor
  calls keep compiling):

  ```csharp
  // GainSummary
  public long TotalBaselineTokens { get; init; }
  public int EstimatedBaselineRuns { get; init; }
  public int MedianInputTokens { get; init; }
  public int MedianOutputTokens { get; init; }
  public long ReadSavedTokens => TotalBaselineTokens - TotalOutputTokens;
  public double? ReadSavingsPercentage => ReadBaseline.SavedPercentage(TotalBaselineTokens, TotalOutputTokens);

  // CommandGainDetail (the per-command total and its SuccessDetail / FailureDetail)
  public long TotalBaselineTokens { get; init; }
  public long ReadSavedTokens => TotalBaselineTokens - TotalOutputTokens;
  public double? ReadSavingsPercentage => ReadBaseline.SavedPercentage(TotalBaselineTokens, TotalOutputTokens);
  ```

- The query: the grouped `SELECT` gains
  `SUM(COALESCE(baseline_tokens, MIN(input_tokens, 8000)))` and `SUM(baseline_tokens IS NULL)`, the literal taken
  from `ReadBaseline.ReaderLimitTokens` as `CountedInSavingsSqlList` is. The two medians follow as two more
  statements in the same command text, each `ORDER BY <column> LIMIT 1 OFFSET (SELECT COUNT(*) …) / 2` under the same
  `WHERE`, and `ReadSummaryAsync` reads them with `NextResultAsync`. One command, one hold of the semaphore, so the
  three figures describe the same rows.

- [ ] **Step 1: Write the failing tests.**
  - Domain: `GainSummary_ReadSavedTokens_IsBaselineMinusOutput` (baseline 1600, output 400 → `1200`, `75.0`),
    `GainSummary_ReadSavingsPercentage_IsNullForALossOrNoBaseline`, and the same two for `CommandGainDetail`.
  - `SqliteTrackerTests`, with `MakeRecord(inputTokens:, outputTokens:, baselineTokens:)`:
    - `GetSummaryAsync_SumsRecordedBaselinesAsync`: baselines 100 and 300, outputs 50 and 50 →
      `TotalBaselineTokens == 400`, `ReadSavedTokens == 300`, `EstimatedBaselineRuns == 0`.
    - `GetSummaryAsync_RowsWithoutBaseline_AreEstimatedAtTheReaderLimitAsync`: inputs 500 and 20000, no baseline →
      `TotalBaselineTokens == 8500`, `EstimatedBaselineRuns == 2`, `TotalInputTokens == 20500`.
    - `GetSummaryAsync_MixedRows_CountsOnlyTheUnrecordedAsEstimatedAsync`: one of each → `EstimatedBaselineRuns == 1`.
    - `GetSummaryAsync_CommandDetails_CarryTheirBaselineAsync`: a passed and a failed `test` row →
      `SuccessDetail`, `FailureDetail` and the command total each hold their own `TotalBaselineTokens`.
    - `GetSummaryAsync_Median_IsTheUpperMiddleOfEachColumnAsync`: inputs 10, 300, 20, 4000 with outputs 11, 5, 9, 7 →
      `MedianInputTokens == 300`, `MedianOutputTokens == 9`; with a fifth row (input 1, output 1) → `20` and `7`.
    - `GetSummaryAsync_Median_CountsOnlyTheRowsTheSummaryCountsAsync`: a `PassthroughMeasured` row, another
      project's row and another command's row, each with input 99999, do not move the median under
      `projectPath` and `commandFilter`.
    - `GetSummaryAsync_EmptyDatabase_HasZeroMediansAndNoEstimateAsync`: all five new figures are 0 and
      `ReadSavingsPercentage` is null.
    - `GetSummaryAsync_RawTotals_KeepTheirMeaningAsync`: with baselines recorded, `TotalSavedTokens` is still the sum
      of `saved_tokens` and `AverageSavingsPercentage` is still `TotalSavedTokens / TotalInputTokens`.
- [ ] **Step 2: Run them.** `dtk dotnet test tests/DotnetTokenKiller.Domain.Tests` and `dtk dotnet test
  tests/DotnetTokenKiller.Infrastructure.Tests --filter "FullyQualifiedName~SqliteTrackerTests"`. Expected: compile
  errors, then FAIL.
- [ ] **Step 3: Implement** the properties, the query and the reader.
- [ ] **Step 4: Run the same commands.** Expected: PASS.
- [ ] **Step 5: Commit.** `git commit -m "feat: sum read baselines and find the median run in the gain summary"`.

### Task 6: The dashboard, `--json` and `--export csv`

**Files:**
- Modify: `src/DotnetTokenKiller.Cli/Formatting/GainDashboardRenderer.cs` (`RenderRecap`, `RenderTable`),
  `src/DotnetTokenKiller.Cli/Commands/GainCommand.cs` (`CsvHeader`, `ExportAsync`)
- Test: `tests/DotnetTokenKiller.Cli.IntegrationTests/Formatting/GainDashboardRendererTests.cs`,
  `tests/DotnetTokenKiller.Cli.IntegrationTests/Commands/GainCommandTests.cs`

**Interfaces:**
- Consumes: the Task 5 members, `CommandRecord.BaselineTokens`.
- Produces the recap, values starting at column 19 as today, in this order:

  ```
  Total commands:    4453
  dotnet printed:    5.1M
  Read without dtk:  1.6M
  Read with dtk:     427.7K
  Tokens saved:      1.2M (73.2%)
  Typical run:       319 → 19 tokens (median)
  Total exec time:   20h33m (avg 16.6s)
  Efficiency meter: █████████████████░░░░░░░ 73.2%
  Read without dtk is estimated for 4453 of 4453 runs: they have no recorded baseline.
  ```

  `dotnet printed` is `TotalInputTokens`, `Read without dtk` is `TotalBaselineTokens`, `Read with dtk` is
  `TotalOutputTokens`, `Tokens saved` is `ReadSavedTokens` and `ReadSavingsPercentage`, both medians go through
  `TokenFormat.Tokens`. When `ReadSavingsPercentage` is null, `Tokens saved` shows the number alone (coloured by
  `SavedColor`) and the meter is 24 `░` with no figure. The last line appears only when
  `EstimatedBaselineRuns > 0`. `GainSummaryJsonContext` needs no change: the new properties serialize as they are.
- The table: `Without Tool` is `TotalBaselineTokens`, `Saved` is `ReadSavedTokens`, the sixth header is `Saved%`
  and shows `ReadSavingsPercentage` (`F1` and `%`, coloured by `PctColor`) or `—` when null, and the impact bar is
  relative to the largest `ReadSavedTokens`.
- `GainCommand.CsvHeader` ends `…,outcome,source,baseline_tokens`; each row appends `BaselineTokens`, empty for null.

- [ ] **Step 1: Write the failing tests.** Give `MakeSummary` in `GainDashboardRendererTests` a baseline
  (`TotalBaselineTokens` on the summary and on each detail) so the existing meter and table tests state their
  expectations against it, then add:
  - `Render_WritesTheRecapInReadOrder`: summary 5 runs, input 2500, baseline 1600, output 400, medians 319 and 19 →
    the six lines `Total commands:    5`, `dotnet printed:    2.5K`, `Read without dtk:  1.6K`,
    `Read with dtk:     400`, `Tokens saved:      1.2K (75.0%)`, `Typical run:       319 → 19 tokens (median)`
    appear in that order (compare their indexes in `console.Lines`).
  - `Render_EfficiencyMeter_FollowsTheReadPercentage`: 75.0% → 18 filled blocks of 24 and ` 75.0%`.
  - `Render_NegativeTotal_ShowsTheNumberAndNoPercentage`: baseline 0, output 470 → a line equal to
    `Tokens saved:      -470` after trimming, no `%` on it, and the meter line holds no `█`.
  - `Render_EstimatedRuns_AddsTheEstimateLine` (`EstimatedBaselineRuns = 3` of 5 →
    `Read without dtk is estimated for 3 of 5 runs: they have no recorded baseline.`) and
    `Render_NoEstimatedRuns_HasNoEstimateLine` (`NotContain("estimated")`).
  - `Render_Table_UsesTheReadBaseline`: a `build (ok)` detail with input 100000, baseline 2000, output 500 → its row
    contains `2.0K`, `1.5K` and `75.0%`, and not `100.0K`.
  - `Render_Table_NegativeRow_ShowsADashForItsPercentage`: replaces `Render_Table_NegativeSavings_EmptyImpactBar`'s
    data with baseline 0, output 1030 → the row contains `-1.0K` and `—`, and no `█`.

  In `GainCommandTests`: update `ExecuteAsync_WithData_DisplaysAllColumnHeaders` (`Saved%` for `Avg%`) and
  `ExecuteAsync_WithData_DisplaysRecapBlock` (the new labels), replace `CsvHeader_EndsWithOutcomeThenSource` with
  `CsvHeader_KeepsItsColumnsAndAppendsBaselineTokens` (`StartWith` today's whole header, `EndWith(
  ",source,baseline_tokens")`), and add:
  - `ExecuteAsync_ExportCsv_WritesTheBaselineOrAnEmptyField`: two history records, `BaselineTokens = 42` and null →
    one row ends `,Run,42`, the other `,Run,`.
  - `ExecuteAsync_JsonMode_CarriesTheReadFiguresBesideTheRawOnes`: parse the output; `TotalInputTokens`,
    `TotalSavedTokens`, `TotalBaselineTokens`, `ReadSavedTokens`, `ReadSavingsPercentage`, `EstimatedBaselineRuns`,
    `MedianInputTokens`, `MedianOutputTokens` are present with the summary's values, and
    `CommandDetails.build.TotalBaselineTokens` too.
  - `ExecuteAsync_JsonMode_NoData_CarriesZeroedReadFields`: the empty summary → `ReadSavingsPercentage` is JSON
    `null`, the other read figures are 0.
  - `ExecuteAsync_DatabaseWrittenBeforeTheBaseline_ReportsWithTheEstimateLineAsync`: a `GainCommand` over
    `new GainReportUseCase(new SqliteTracker($"Data Source={path}"))` on a temp file whose `commands` table was
    created by hand with `develop`'s columns (no `baseline_tokens`) and holds one row timestamped now (input 20000,
    output 100, `Filtered`) → the output contains `Read without dtk:  8.0K` and
    `Read without dtk is estimated for 1 of 1 runs`; a second `RecordAsync` with a baseline then succeeds and the
    next run of the command says `1 of 2 runs`.
- [ ] **Step 2: Run them.** `dtk dotnet test tests/DotnetTokenKiller.Cli.IntegrationTests --filter
  "FullyQualifiedName~GainDashboardRendererTests"`, then the same with `GainCommandTests`. Expected: FAIL.
- [ ] **Step 3: Implement** the renderer and the export. Leave `RenderCoverage` untouched.
- [ ] **Step 4: Run the same commands**, then `--filter "FullyQualifiedName~CliConfiguratorTests"` (the `gain` help
  snapshot must be unchanged). Expected: PASS.
- [ ] **Step 5: Commit.** `git commit -m "feat: gain reports what would have been read without dtk"`.

### Task 7: Docs and changelog

**Files:**
- Modify: `README.md` (line 10, *Features at a Glance*, the `dtk gain` example), `docs/index.md` (the lede and the
  `dtk-stats` block), `docs/articles/token-analytics.md`, `CHANGELOG.md`

None of these passages is bound by a test: `ExamplesBindingTests` binds only the `**Raw**`/`**dtk**` example blocks,
and `DocsBindingTests` only checks that command names appear in `README.md`.

- [ ] **Step 1: Check the figure before writing it.** Read the default of `BASH_MAX_OUTPUT_LENGTH` in Claude Code's
  documentation (its environment variables list). If it is 30,000 characters, use the sentence in Step 3 as written.
  If it differs or cannot be confirmed, write that sentence without naming Claude Code or a character count, say so
  in the PR description, and do not change `ReaderLimitTokens`: that figure is the spec's.
- [ ] **Step 2: Re-word the percentages as compression of dotnet's output.**
  - `README.md:10`: "…with `dtk` to cut dotnet's output by 60–90% — per-command filters, …" (the rest unchanged).
  - *Features at a Glance*: each `(~N% savings)` becomes `(~N% of dotnet's output removed)`.
  - `docs/index.md`: "Same information, 60&ndash;90% less output."; each `<dd>` of the stats block becomes
    `of <command> output` (`<dd>of build output</dd>`).
- [ ] **Step 3: `docs/articles/token-analytics.md`.** Replace the example output with a real one (Step 4), update
  the recap table (the six lines of Task 6 and the estimate line) and the columns table (`Without Tool`: what the
  row's runs would have put in front of the reader; `Saved`: net, can be negative; `Saved%` in place of `Avg%`: the
  row's net saving over its baseline, `—` for a loss). Add a section **Raw output and what a reader receives**
  before *Filtering by Command* that says, in this order: `dotnet printed` is everything dotnet wrote; an agent
  rarely reads all of it; `Read without dtk` applies the reader's own limit to each run, namely the last N lines
  when the run was capped with `--max-lines N` (which is what the hooks turn `| tail -N` into), otherwise at most
  8,000 tokens, about the 30,000 characters Claude Code keeps of one Bash result; runs recorded before this version,
  or folded by an older dtk, have no baseline and are estimated with the 8,000-token rule alone; it is an estimate
  with a stated rule, not a measurement. Add the new JSON properties to *JSON Output* and `baseline_tokens` (empty
  when none was recorded) to *CSV Columns*; in *How Token Counting Works*, add that a capped run's raw tail is
  tokenized too.
- [ ] **Step 4: Produce the sample output from a real run.** Copy a tracking database into a scratch directory, run
  the branch's build on the copy with `DTK_DB_PATH` (never on the live file), and paste `dtk gain` into
  `README.md` and `dtk gain --days 7` into `token-analytics.md`. Add one sentence under the README sample pointing
  at the new section.
- [ ] **Step 5: `CHANGELOG.md`, `[Unreleased]`.** Under *Changed*: `dtk gain` leads with `Read without dtk` (the
  rule in one sentence), keeps the raw total as `dotnet printed`, adds `Typical run`, shows net savings (a command
  whose verdict lines outweigh its output shows a negative figure and no percentage), and the table's `Avg%` is now
  `Saved%`. Under *Added*: the `--json` properties and the `baseline_tokens` CSV column; existing fields keep their
  meaning; rows without a recorded baseline are estimated and counted on their own line.
- [ ] **Step 6: Run** `dtk dotnet test tests/DotnetTokenKiller.Cli.IntegrationTests --filter
  "FullyQualifiedName~DocsBindingTests"` and `dtk dotnet test tests/DotnetTokenKiller.Application.Tests --filter
  "FullyQualifiedName~ExamplesBindingTests"`. Expected: PASS.
- [ ] **Step 7: Commit.** `git commit -m "docs: what gain's figures mean, and percentages as compression of
  dotnet's output"`.

### Task 8: Whole-branch verification

- [ ] **Step 1:** `dtk dotnet build DotnetTokenKiller.slnx`. Expected: `0 errors, 0 warnings`.
- [ ] **Step 2:** `dtk dotnet test tests/DotnetTokenKiller.Domain.Tests`, then `Application.Tests`, then
  `Infrastructure.Tests`, then `Cli.IntegrationTests` class by class for `GainCommandTests`,
  `GainDashboardRendererTests`, `PipeCommandTests`, `CliConfiguratorTests` and `DocsBindingTests`. Expected: PASS,
  `SavingsBaselineTests` included and its baseline file untouched (`git status` shows no change under
  `benchmarks/`).
- [ ] **Step 3:** `dtk dotnet format DotnetTokenKiller.slnx --no-restore --verify-no-changes`. Expected: exit 0.
- [ ] **Step 4:** One run by hand through the built binary, with scratch `DTK_DB_PATH` and `DTK_TEE_DIR`: pipe
  `tests/DotnetTokenKiller.Application.Tests/Fixtures/dotnet_test_failures.txt` into `dtk pipe test --exit-code 1
  --max-lines 6`, then `dtk gain`. Expected: `Read without dtk` is far below `dotnet printed`, there is no estimate
  line, and `Typical run` shows the run's two token counts.
- [ ] **Step 5:** Open the PR against `develop`. Its description names the accepted limit (a row folded by an older
  dtk is estimated), the outcome of Task 4 Step 6 and of Task 7 Step 1, and that the AOT parity case `gain`
  (`ParityCases`) covers the new output in CI.
