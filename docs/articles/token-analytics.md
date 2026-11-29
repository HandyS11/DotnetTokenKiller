# Token Analytics

DTK tracks token counts for every run, comparing the raw `dotnet` output against the filtered result. This lets you estimate how much context you're saving, by a stated rule (see [Raw output and what a reader receives](#raw-output-and-what-a-reader-receives)).

## Viewing Analytics

```sh
dtk gain                       # last 30 days (default)
dtk gain --days 7              # last 7 days
dtk gain --project             # current project only
dtk gain --command build       # filter to a specific command (build, test, restore, clean, format, "list package", publish, pack)
dtk gain --json                # machine-readable JSON output
dtk gain --export csv          # export raw records as CSV
```

### Example Output

```sh
DTK Token Savings (Global Scope, last 7 days)
════════════════════════════════════════════════════════════

Total commands:    878
dotnet printed:    871.0K
Read without dtk:  714.5K
Read with dtk:     104.1K
Tokens saved:      610.3K (85.4%)
Typical run:       359 → 19 tokens (median)
Total exec time:   5h30m (avg 22.5s)
Efficiency meter: █████████████████████░░░ 85.4%
Read without dtk is estimated for 878 of 878 runs (no recorded baseline).

By Command
─────────────────────────────────────────────────────────────────────────────────────────
 Command               Runs   Without Tool   Used by Tool    Saved   Saved%   Impact
─────────────────────────────────────────────────────────────────────────────────────────
 build (ok)             148          65.7K           4.1K    61.6K    93.8%   ███░░░░░░░
 build (fail)            49          42.6K           5.4K    37.3K    87.4%   ██░░░░░░░░

 ef migrations (ok)       1             40             44       -4        —   ░░░░░░░░░░

 format (ok)             59              0            590     -590        —   ░░░░░░░░░░
 format (fail)            4            396            227      169    42.7%   █░░░░░░░░░

 jb cleanupcode (ok)     27         208.1K            912   207.2K    99.6%   ██████████

 publish (ok)             1            676            119      557    82.4%   █░░░░░░░░░

 restore (ok)             1              0             12      -12        —   ░░░░░░░░░░

 test (ok)              395         147.4K          25.8K   121.6K    82.5%   ██████░░░░
 test (fail)            190         249.1K          66.9K   182.2K    73.1%   █████████░

 tool restore (ok)        3            404             91      313    77.5%   █░░░░░░░░░
─────────────────────────────────────────────────────────────────────────────────────────
```

This sample comes from a database recorded before baselines existed, so every run is estimated, as the line under the recap says.

### Columns

The header line shows the title and active scope (`Global Scope` or `Project Scope`,
with `, last N days` and `, command: <name>` suffixes when the corresponding filters are set).

The recap block above the table replaces the old in-table `TOTAL` row:

| Line | Description |
|------|-------------|
| **Total commands** | Number of tracked runs across all commands |
| **dotnet printed** | Total tokens in everything `dotnet` wrote, the raw output |
| **Read without dtk** | Total tokens the reader of each run would have received without dtk (see [Raw output and what a reader receives](#raw-output-and-what-a-reader-receives)) |
| **Read with dtk** | Total tokens in the filtered DTK output |
| **Tokens saved** | Read without dtk minus Read with dtk, net of every run's verdict line, with the overall percentage in parentheses |
| **Typical run** | Two independent medians, as `input → output` tokens: the median of what `dotnet` printed per run, then the median of what DTK printed per run. They need not come from the same run |
| **Total exec time** | Summed wall-clock time, with the per-run average in parentheses |
| **Efficiency meter** | A 24-character `█`/`░` bar proportional to the overall savings percentage |

When some runs have no recorded baseline, one more line follows the meter: `Read without dtk is estimated for {n} of {total} runs (no recorded baseline).`

The `By Command` table splits each command into `(ok)` / `(fail)` rows, with a blank
spacer row between commands so each group reads as one block:

| Column | Description |
|--------|-------------|
| **Command** | The `dotnet` subcommand (build, test, restore, clean, format, list package, publish, pack), suffixed `(ok)` or `(fail)` |
| **Runs** | Number of times the command was executed |
| **Without Tool** | Tokens the row's runs would have put in front of the reader without dtk |
| **Used by Tool** | Total tokens in the filtered DTK output |
| **Saved** | Net tokens saved: Without Tool − Used by Tool, summed over the row's runs. It can be negative, when a command's verdict lines outweigh its output (a `format` run with nothing to format); colored green when positive, grey when zero, red when negative |
| **Saved%** | The row's net saving over its Without Tool figure; `—` for a loss. Colored green ≥ 80%, yellow 40–79%, red < 40% |
| **Impact** | A 10-character `█`/`░` bar proportional to the row's saved tokens relative to the largest row (rows with non-positive savings render an empty bar) |

## Raw output and what a reader receives

`dotnet printed` is everything `dotnet` wrote. An agent rarely reads all of it: a command piped into `tail`, or a tool that keeps only the end of a long result, shows it a part.

`Read without dtk` applies the reader's own limit to each run. When the run was capped with `--max-lines N` (which is what the hooks turn `| tail -N` or `| head -N` into), the reader would have received the last N lines of the raw output. Otherwise it would have received the raw output. Either way a baseline is never more than 8,000 tokens, capped or not, which is about the 30,000 characters Claude Code keeps of one Bash result (`BASH_MAX_OUTPUT_LENGTH`). The figure never exceeds the raw tokens. The limit is applied to the baseline only, so a run in which dtk itself printed more than 8,000 tokens counts in full and can show a loss.

Runs recorded before this version, or folded by an older dtk, have no baseline and are estimated with the 8,000-token rule alone. The line under the recap counts them. `Read without dtk` is an estimate with a stated rule, not a measurement.

`Tokens saved` and its percentage are measured against `Read without dtk`. The old percentage of `dotnet printed` is still in `--json` as `AverageSavingsPercentage`.

## Filtering by Command

Use `--command` to see savings for a single `dotnet` subcommand:

```sh
dtk gain --command build        # build runs only
dtk gain --command test --days 7
dtk gain --command restore --project
dtk gain --command build --export csv > build-savings.csv
dtk gain --command "list package"   # quote it: the slug contains a space
```

The filter is exact-match on the command slug recorded at run time (`build`, `test`, `restore`, `clean`, `format`, `list package`, `publish`, `pack`).

## JSON Output

Use `--json` for machine-readable output, useful for CI pipelines or dashboards:

```sh
dtk gain --json
```

The existing properties (`TotalInputTokens`, `TotalOutputTokens`, `TotalSavedTokens`, `AverageSavingsPercentage`) keep their meaning and stay based on the raw output. The summary adds `TotalBaselineTokens`, `EstimatedBaselineRuns`, `MedianInputTokens`, `MedianOutputTokens`, `ReadSavedTokens` and `ReadSavingsPercentage`; each command detail adds `TotalBaselineTokens`, `ReadSavedTokens` and `ReadSavingsPercentage`. A percentage is `null` when the baseline is 0 or the saving is negative.

## CSV Export

Use `--export csv` to export the raw per-run tracking records. This outputs a CSV to stdout that can be piped to a file or a spreadsheet tool:

```sh
dtk gain --export csv > savings.csv
dtk gain --export csv --days 7
dtk gain --export csv --project
```

### CSV Columns

| Column | Description |
|--------|-------------|
| `timestamp` | ISO 8601 timestamp of the run |
| `command` | The `dotnet` subcommand (build, test, restore, clean, format, list package, publish, pack) |
| `project_path` | Working directory when the command ran |
| `input_tokens` | Estimated tokens in the raw output |
| `output_tokens` | Estimated tokens in the filtered output |
| `saved_tokens` | `input_tokens` − `output_tokens`, clamped at zero |
| `savings_pct` | `saved_tokens` as a percentage of `input_tokens` |
| `execution_time_ms` | Wall-clock time for the command in milliseconds |
| `success` | `1` when the command exited with 0, else `0` |
| `outcome` | How the output was produced (see [Filter coverage](#filter-coverage)) |
| `source` | `Run` or `Pipe` (see [Filter coverage](#filter-coverage)) |
| `baseline_tokens` | Tokens the reader would have received without dtk; empty when the run has none recorded. The row's read saving is `baseline_tokens` − `output_tokens` |

Fields containing commas, quotes, or newlines are RFC 4180-quoted.

## Filter coverage

`dtk gain` measures what dtk saved. `dtk gain --coverage` measures what it did **not** — every
command that ran unfiltered, ranked by the tokens at stake:

```sh
dtk gain --coverage
```

Each row carries:

- **Command** — the `dotnet` subcommand as invoked.
- **Outcome** — `Filtered` when a filter produced the output; `RawTailFallback` when its
  filter produced nothing, whatever the exit code, so the raw tail was emitted instead; `FilterFaulted` when
  the filter threw and dtk showed the whole raw output followed by a status line; `PassthroughMeasured` when no
  filter is registered for that subcommand but the output was still captured and counted; and
  `PassthroughUnmeasured` when the output was not captured, so its size is unknown (shown as
  `not measured`): a run that keeps the terminal attached (`dotnet run`, `dotnet watch`, an
  `--interactive` run), and, even where a filter exists, a run made raw with `DTK_RAW=1` and a
  machine-readable run (`list package --format json`, an MSBuild `-getProperty` query).
- **Source** — `run` for output dtk produced itself, `pipe` for output supplied through
  `dtk pipe`. Piped runs are tracked separately because dtk did not control the invocation and
  cannot vouch for the exit code it was not given.

It composes with `--days`, `--project`, `--command`, and `--json`, but not with `--export`.

The ranking is what makes the next filter a data-driven choice rather than a guess: the command at
the top of the unfiltered list is the one costing the most tokens today.

## Resetting Data

To clear tracking data:

```sh
dtk reset           # prompts for confirmation
dtk reset --force   # skips confirmation
dtk reset --all     # also removes tee logs and config file
dtk reset --all --force  # full cleanup without confirmation
```

`--all` removes all dtk state: the tracking database records, all tee log files, and the configuration file. This is useful for a full uninstall or to start fresh.

## How Token Counting Works

DTK uses the [Microsoft.ML.Tokenizers](https://www.nuget.org/packages/Microsoft.ML.Tokenizers) library to count tokens. The tokenizer model is configurable — see [Configuration](configuration.md#tokenizer-models) for available models.

By default, DTK uses `cl100k_base` (the encoding used by GPT-4 and GPT-3.5-turbo). Both the raw command output and the filtered result are tokenized, and the difference is recorded per run. A run capped with `--max-lines` also has the tail of its raw output tokenized, for its baseline.

## Storage

Tracking data is stored in a SQLite database at `%LOCALAPPDATA%/dtk/tracking.db` (configurable via `tracking.dbPath` in [config](configuration.md)). Old records are automatically purged based on the `retentionDays` setting (default: 90 days).
