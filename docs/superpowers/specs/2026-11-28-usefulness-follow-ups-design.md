# Usefulness follow-ups: safe verdicts on re-read runs, honest `gain` — design

Date: 2026-11-28. Status: approved by the user 2026-11-28 ("go on", to the draft and its assumed options).
Branches, off `develop` and merged in this order: `fix/pipe-test-verdict` (item 1), `feat/log-filtered-and-capped-failures` (items 2 and 3, which build on
item 1 in `DotnetTestFilter.cs`), `feat/gain-read-baseline` (item 4).

Source: the usefulness analysis of 2026-11-28, asked for by the user ("is it really useful in its actual form or
not"). It used the tracking database of this machine (7,928 runs, 2026-08-30 → 2026-11-28, 21 projects), Claude
Code's transcripts for November 2026 (2,535 `dotnet build`/`dotnet test` invocations) and head-to-head runs on the
sample projects with the installed dtk 0.13.0, the `develop` build at 0bf5654, rtk 0.43 and SDK 10.0.301. Every
finding below was re-checked against `develop` at 0bf5654 before this was written.

Decided by the user (2026-11-28): "create a spec to keep on" after reading the analysis, then "go on" to the draft.
That approves the scope and the author's picks below, and takes the assumed option of each open decision: the
harnesses are frozen, the public figure is re-worded, and item 1 goes out with 0.14.

Calls made by the author rather than the user (check these):

- The scope: four items. Three of them (1, 2, 3) are not in the analysis the user read; they came out of the recon
  for this document, when a piped test log printed `✓` over twelve failures.
- Item 1 has two rules: a summary that declares failures overrules a zero exit code everywhere, and a `dtk pipe`
  without `--exit-code` tells the test filter the code was not given, so compile errors in the log count too. The
  second rule was added after the builder check found a piped log with 34 compile errors printing `✓ 3 passed`.
- Item 2 adds `dtk log <subcommand> --filtered` (the name is the author's) and points the cap's footer, the hidden
  warnings hint and the agent rule at it, except for `jb cleanupcode` and `stryker`, whose filters need more than
  the saved text.
- Item 3 changes only capped test runs; a capped build keeps today's listing.
- Item 4 changes the headline of `dtk gain` to a *read* baseline and keeps the raw total as a secondary line; the
  reader limit is 8,000 tokens. A row folded by an older dtk loses its baseline and is reported as estimated.
- Three PRs. Item 1 is a wrong verdict in every released version and is its own small PR, so it can go out with
  0.14 (not tagged yet: `[Unreleased]` still holds its entries); the rest is 0.15.

The decisions that were the user's, each settled on its assumed option by the "go on":

1. **Harnesses**: freeze (no new integration until someone other than the author uses one) or prune. Either way no
   code in this change. The README's "17 AI coding agents" stays as it is under a freeze.
2. **Public wording**: the README and docs say "60–90% fewer tokens". Item 4 re-words that as compression of dotnet's
   output and adds what an agent actually reads. Keep, re-word (assumed), or drop the figure.
3. **Release**: item 1 in 0.14 (assumed, if the tag is not cut) or everything in 0.15.

## Why

The analysis found the filters doing their job. On the sample projects, in tokens:

| Scenario | plain `dotnet` | `-v q --nologo` | `rtk dotnet` | dtk 0.13.0 |
|---|---|---|---|---|
| Failing build, 22 errors | 3,400 | 3,383 | 3,426 | 555 |
| Build with 34 warnings | 5,060 | 5,005 | 294 | 85 |
| 12 failing tests | 2,407 | 539 (names only) | 1,495 | 767 |

It also found that the number dtk reports about itself is not the number that matters:

- `dtk gain` says 12.3M tokens saved (94.1%). The median raw run is 319 tokens; the top 1% of runs are 57% of the
  saving; one 3.1M-token build is 25% of it, and no harness would have handed that to a model.
- Agents truncate on their own. Of 2,535 invocations, 66% were piped into `tail`/`head` (median 6 lines, 48% at 5 or
  fewer), 19% ran plainly, 7.5% went to a file, 7% into `grep`.
- With those habits applied, the saving is about 2.3M tokens all-time, about 300 per run, about 1% of November's
  fresh input tokens (4% with the headline figure). That estimate is a model, not a measurement.
- 0.14 widens the gap. It turns `| tail -N` into `--max-lines N`, so the recorded output shrinks to N lines while the
  recorded input stays the whole raw output. A 12-failure run capped at 6 lines records 2,407 → 111 tokens, "95%
  saved", when `tail -6` of plain dotnet would have been about as short.

What agents actually get from dtk is a verdict they can trust in a few lines, and a way to read more without running
again (`dtk log`: 98 uses in November; `DTK_RAW=1`: 0.9% of invocations). The recon for this document found that
second path is the weak one, and 0.14 sends far more runs down it:

- **A wrong verdict.** `dtk pipe test` fed a saved run whose summary says `Failed: 12, Passed: 9` prints
  `✓ dotnet test: 9 passed` and no failure, in 0.13.0 and on `develop`. The summary line alone reproduces it.
  `--exit-code` defaults to 0 and the test filter then ignores every failure it parsed. A log in which one project
  did not compile (34 `error CS…` lines) and another passed prints `✓ dotnet test: 3 passed` the same way.
  `dtk pipe build` in the same position prints `⚠ dotnet build: 22 errors, 0 warnings` with the errors. In
  November's transcripts 21 of 49 `dtk pipe test` calls passed no exit code.
- **The cap points at raw output.** A capped run ends `… 31 more lines (dtk log)`. `dtk log test` prints dotnet's raw
  output, the 2,407 tokens the filter had cut to 767. The filtered way, `dtk log test --full | dtk pipe test`, is
  the command that prints the wrong `✓`.
- **A small cap spends its lines badly.** `--max-lines 6` on twelve failures shows the first failure in full, half of
  the second, and hides ten names. One failed test in three test runs is the common case here (1,518 failed runs
  against 3,556 passed).

## Goals

1. A test log read back through dtk never shows `✓` when its own summary declares failures, or when no exit code
   was given and the log shows a project that did not compile.
2. What a cap cut can be read filtered, in one command, with the run's real verdict.
3. A capped failing test run names as many failures as its lines allow before it details any.
4. `dtk gain` leads with what the reader would have received without dtk, and shows how typical a run is.

## Non-goals

- No new harness integration, and none removed (open decision 1).
- No change to the filters that save about nothing (`format`'s verdict line on an empty output, `ef migrations`,
  `pack`, a failing `tool restore`). A verdict line on a silent command is worth its ten tokens.
- No compact listing for a capped *build*. Failing builds are short (median 95 tokens filtered); noted for later.
- No inference of the exit code in `dtk pipe`: it stays "passed, never inferred"
  (docs/superpowers/specs/2026-07-28-pipe-mode-design.md).
- No change to the tee log's header: `TeeLogHeader.TryReadFields` rejects unknown keys.
- No new agent rule line. One existing line is re-worded (item 2).
- Still open from earlier work, not in this change: per-project counts on a multi-project `dotnet test`; the docs
  note that a direct `sqlite3 tracking.db` read lags until a reader folds the journal; `--names` durations; a
  tracking version column; the doctor's newer-release check; the Deferred table of
  docs/superpowers/specs/2026-11-02-agent-review-fixes-design.md and its successors.

## Anti-goals

- **A `✓` over declared failures**, whatever exit code was passed.
- **A `gain` figure that improves when the agent reads less.** No baseline may exceed the raw tokens, and a capped
  run's baseline must shrink with its cap.
- **A compact listing that changes the verdict line, the failure count, or the exit code**, or that fires when the
  full listing fits.
- **`dtk log --filtered` running dotnet, writing a tee log, or changing the saved one.**
- **A failure report from a stray line on a run known to have passed.** When dtk ran the command, or `--exit-code 0`
  was passed, only a summary's declared count may overrule the zero: a test may print an error-shaped line (this
  repository's own tests do).

## Constraints

- `TreatWarningsAsErrors`, the SonarQube parity block, `IsAotCompatible`. A new option on a settings class must be a
  plain `bool`, or `AotParityTests` is extended first (`CommandSettingsAotGuardTests`).
- `SavingsBaselineTests` is hard-gated: any scenario whose output changes is regenerated with `update-baseline`, and
  the diff is reviewed.
- Tracking stays additive. A 0.13 or 0.14 dtk sharing the database and its `.pending/` journal must still record,
  fold and report; rows written before this change stay readable.
- `IntegrationInstructions.AgentRules` stays four lines. Changing its text makes installed copies stale, which the
  doctor already reports; `dtk hook codex` and its `timeout` do not change.
- Every number printed uses `CultureInfo.InvariantCulture`.
- The example pages and the README example are generated from real runs (`ExamplesBindingTests`); regenerate, do not
  hand-edit.

## Approaches

### Item 1: a piped test log with no exit code

- **1A, fix the filter.** On a zero exit code, when a test summary declares one or more failed tests,
  `DotnetTestFilter` renders the failures and a `⚠` status line, as `MsBuildDiagnosticReport` already does for
  declared errors. Narrow, and it also covers a wrapper that swallows the exit code. Alone, it misses the log whose
  build failed: a compile error has no summary line, and error-shaped lines cannot overrule a known zero.
- **1B, an unknown exit code for every filter.** `--exit-code` becomes optional and `IOutputFilter.Apply` receives
  "unknown". Correct in principle, but it changes the contract of every filter.
- **1A plus a narrow 1B (picked).** 1A as above, and `dtk pipe` records in `FilterContext` whether `--exit-code` was
  given. Only the test filter reads it. `IOutputFilter.Apply` does not change.
- **1C, infer the code from the text.** Reverses the pipe-mode design and makes `dtk pipe`'s own exit status a guess.

### Item 2: reading what a cap cut

- **2A, nothing new.** With item 1 fixed, `dtk log test --full | dtk pipe test` lists every failure under a `⚠`.
  Long to type, the verdict is weaker than the run's own, and the footer still names plain `dtk log`.
- **2B, `dtk log <subcommand> --filtered` (picked).** The saved log already holds the raw output, the command and the
  exit code. One command re-applies the filter with the real exit code.
- **2C, save the filtered output too.** Doubles the tee writes on every run and needs a header change that an older
  dtk would reject.

### Item 3: a small cap on many failures

- **3A, compact listing when the full one does not fit (picked).** One line per failure: name, first line of the
  message, location.
- **3B, names only.** Fits more, but an agent fixing one test still needs the message, and usually gets it in 3A.
- **3C, leave the head cut.** Free, and wrong for the common `tail -5` on a run with three failures.

### Item 4: the baseline of `gain`

- **4A, a read baseline recorded per run (picked).** What plain dotnet would have put in front of the reader of that
  same call: the last N lines under `--max-lines N`, otherwise the raw output up to a reader limit.
- **4B, cap the old figure at display time.** No new column, but it cannot know a run's cap, which is the largest
  correction.
- **4C, keep the figure and add a caveat.** Honest in the docs, misleading on the screen.

## Design

### 1. `✓` never contradicts a test summary

`src/DotnetTokenKiller.Application/Filters/DotnetTestFilter.cs` decides the verdict from the exit code alone. Its
failure branch requires `exitCode != 0`; with a zero exit code a run with `state.TotalFailed > 0` falls through to the
passing status line.

Two rules, both ending in a `⚠` status line that carries the counts a failed run would print:

```
FAILURES (12):
  …
⚠ dotnet test: 12 failed, 9 passed (1 project, 0.05s)
```

- **A summary overrules a zero exit code.** When the exit code is 0 and a parsed summary declares failed tests
  (VSTest's `Failed!  - Failed: N`, the Microsoft.Testing.Platform summary), the failures are rendered as a failed
  run renders them. This holds for a run, for `--exit-code 0`, and for no `--exit-code`.
- **No exit code given.** `dtk pipe` sets a flag in `FilterContext` when `--exit-code` is absent from its command
  line. With that flag, the test filter reports whatever it would report on a failed run: parsed failures without a
  summary, and a project that did not compile (`⚠ dotnet test: 0 failed, 3 passed · 1 project did not build (34
  errors) …`). Without anything of the kind, the output is today's `✓`.

When the exit code is known to be 0, failure-shaped and error-shaped lines without a summary count still change
nothing: the existing guard stays. `dtk pipe` still returns `--exit-code` (0 when absent) as its own status.
`--fail-on-empty` and the tracked `Success` are untouched. `dtk pipe build` already prints `⚠` for parsed errors and
does not change.

### 2. `dtk log <subcommand> --filtered`

A new `bool` option on `dtk log`. It selects the log the command would otherwise print (`--index` and `--all`
apply), reads its whole body, and runs it through that subcommand's filter with the exit code from the log's header,
marked as given. The filter gets the context `dtk pipe` builds (`PipeFilterUseCase`: `Source = Pipe`, a working
directory, the test options; no work-tree changes, no snapshot), with the log's own `# cwd:` as working directory
and, where a filter reads the run's arguments (`ef`'s verb), those of the log's `# command:` line. So
`dtk log build --filtered` lists every warning, and `dtk log test --filtered` lists every failure under the run's
own `✗`.

- It accepts the display options `dtk pipe` accepts (`--max-lines`, and on `test`, `--names` and `--show-output`).
  `--filtered` with `--lines`, `--full` or `--list` is a usage error.
- It works for every subcommand `dtk pipe` accepts and says what it could not compute as `dtk pipe` does
  (`jb cleanupcode`'s changed files). A log of a subcommand without a filter is a usage error naming `dtk log`.
- A truncated log (`TeeTruncationMarker`) is filtered as far as it goes, and the output says the log was truncated.
- It exits 0 when it printed a filtered run, whatever the saved exit code was. It writes no tee log. It is tracked as
  a `Pipe`-source run, so `gain` counts what was read.
- Three texts name it instead of longer forms:
  - the cap's footer, whose target `FilteredOutputPipeline` chooses (`footerTarget`): `dtk log` becomes
    `dtk log <subcommand> --filtered`, except for `jb cleanupcode` and `stryker`, whose filters need a snapshot or a
    report file the log does not hold and which keep `dtk log`. `rerun without --max-lines`, used when no log was
    kept, does not change;
  - the hidden-warnings hint in `MsBuildDiagnosticReport`, which keeps the run's own verb:
    `(dtk log <verb> --filtered)` for build, publish and pack;
  - the second agent rule: `dtk log test --filtered` shows what a cap cut, plain `dtk log` shows dotnet's own output.

### 3. A capped test run lists failures one per line

`FilterContext` carries the cap. When `--max-lines N` is set and the full failure listing has more than N lines,
`DotnetTestFilter` renders the compact listing instead: one line per failure, or per group where 0.14 groups
identical failures.

```
FAILURES (12), one line each:
  SampleApp.Tests.MultiFailure.ExceptionTests.Throws_InvalidOperation — System.InvalidOperationException : Simulated invalid-operation during test (ExceptionTests.cs:11)
  SampleApp.Tests.MultiFailure.ExceptionTests.Throws_NotImplemented — System.NotImplementedException : Feature not yet implemented (ExceptionTests.cs:23)
  …
… 7 more lines (dtk log test --filtered)
✗ dotnet test: 12 failed, 9 passed (1 project, 0.05s)
```

- The name is the one the full listing prints. The message is its first line, cut at a fixed length. The location is
  omitted when the failure has no `SourceRef`. Durations are dropped.
- If the full listing fits in N lines, nothing changes. If the compact one does not fit either, `OutputCap` cuts it
  as today.
- `--show-output` and `--names` are ignored by the compact listing; the footer's command shows them.
- The status line and the exit code are those of the full listing.

### 4. `dtk gain` reports what would have been read

Each tracked run records one more figure, the **read baseline**: the tokens plain dotnet would have put in front of
the reader of the same call.

- Under `--max-lines N` (typed, or converted from `| tail -N` or `| head -N` by the hook): the tokens of the last N
  lines of the raw output, ANSI stripped.
- Otherwise: the raw tokens, at most the reader limit of 8,000 tokens. That is about 30,000 characters of MSBuild
  output (3.7 to 4.3 characters per token on the samples), Claude Code's default cap on a Bash result.
- A passthrough run's baseline is its input. A baseline never exceeds the raw tokens.

Storage: a nullable `baseline_tokens` column (`SqliteSchemaMigrator.EnsureColumnAsync`) and a `BaselineTokens` field
in `PendingRecord`. `NULL` means "no baseline recorded"; such a row is reported with the reader-limit rule alone,
since its cap is not known. That covers rows written before this change and, accepted as a known limit, rows an
older dtk folded from the shared journal: `PendingRecordJournal` claims every pending file and an older reader drops
the field it does not know. This repository pins an older dtk as its local tool, so the two do mix here.

Display (a sketch; figures invented):

```
Total commands:    4453
dotnet printed:    5.1M
Read without dtk:  1.6M
Read with dtk:     427.7K
Tokens saved:      1.2M (73.2%)
Typical run:       319 → 19 tokens (median)
```

- "Tokens saved", the meter, and the per-command table's "Without Tool" and "Saved" columns use the read baseline.
  Totals are net: a command whose verdict lines outweigh its input shows a negative saving and no percentage.
- When the window contains rows without a recorded baseline, one line says how many and that they are estimated.
- `--json` and `--export csv` gain the new figure under a new name; existing fields keep their meaning.
- `--coverage` is unchanged: it ranks by raw tokens, which is what a missing filter leaves on the table.

### Docs

- `README.md`, `docs/index.md`, `docs/articles/token-analytics.md`: the percentages per filter are stated as "of
  dotnet's output" (they come from the benchmark corpus and stay true as such); a short section explains raw output
  against what a reader receives, with the cap and reader-limit rules. The sample `gain` output is regenerated.
- `docs/articles/usage.md` and the skill reference (`SharedInstructionArtifacts`): `dtk log --filtered`, the compact
  listing, the `⚠` on a piped test log, and that `--exit-code` gives the exact verdict.
- `CHANGELOG.md` `[Unreleased]`: one entry per item; item 1 under Fixed, naming the wrong `✓`.

## Verification

- Item 1: filter tests on the real VSTest fixture and on the MSTest and xUnit v3 Microsoft.Testing.Platform fixtures,
  each with exit code 0: `⚠`, every failure listed, never `✓`. `dotnet_test_compile_errors_mixed_passing.txt` with
  no exit code given prints `⚠` and the build failure; with a known zero it prints today's `✓`. A passing run with a
  failure-shaped line in a test's output still prints `✓`. A CLI integration test pipes a failed sample run with no
  `--exit-code`.
- Item 2: a failing sample run, then `dtk log test --filtered` prints the same body and `✗` line the run printed
  without a cap; an `ef` log filtered with its saved verb; the usage errors; a truncated log; no new file in the tee
  directory; the three texts, with `jb cleanupcode` and `stryker` keeping `dtk log` in the footer.
- Item 3: the 12-failure sample at `--max-lines 6` names five failures; at a cap the full listing fits, the output is
  byte for byte today's; grouped failures; a failure without a location.
- Item 4: baseline of a capped run equals the token count of its raw tail; never above raw; a database written by
  0.13.0 opens, reports with the estimate line, and accepts new rows; a 0.13.0 binary still records into and reads a
  database this version has migrated. Renderer tests for the new lines and the negative row.
- `SavingsBaselineTests` regenerated where output changed; the full suite, format check and the AOT parity tests.
- Afterwards, with 0.14 and this change installed for two weeks: the share of capped failing runs followed by
  `dtk log --filtered` rather than a re-run, and `gain`'s read figure against the transcripts' own totals.

## Left to the builder

- The wording of the `⚠` line, the compact header, the truncated-log note and the usage errors.
- The message cut length in the compact listing, and whether a shared namespace prefix is shortened.
- How `FilterContext` carries the cap and the "no exit code given" flag, how `dtk pipe` learns that `--exit-code`
  was absent (a nullable option needs `AotParityTests` extended first), and where the last-N-lines token count is
  taken in `FilteredOutputPipeline`.
- Whether the reader limit is a constant or a `tracking` configuration key; the JSON and CSV field names.
- How the median is computed in `SqliteQueryReader`, and the exact dashboard layout.
- The option's final name if `--filtered` collides or reads badly in `dtk log --help`.
- Checking Claude Code's current Bash output limit before the 8,000 figure is written into the docs.
