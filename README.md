<div align="center">

<img src="./icon.png" alt="DotnetTokenKiller" width="128" />

# DotnetTokenKiller

**A .NET CLI proxy that reduces LLM token usage by filtering the verbose output of `dotnet` commands
down to only what matters.**
Prefix `build`, `test`, `restore`, `clean`, `format`, `list package`, `publish`, `pack` and more with `dtk` for
to cut dotnet's output by 60–90% — per-command filters, token analytics, and one-command setup for 17 AI coding agents.

[![CI](https://github.com/HandyS11/DotnetTokenKiller/actions/workflows/ci.yml/badge.svg)](https://github.com/HandyS11/DotnetTokenKiller/actions/workflows/ci.yml)
[![CD](https://github.com/HandyS11/DotnetTokenKiller/actions/workflows/publish.yml/badge.svg)](https://github.com/HandyS11/DotnetTokenKiller/actions/workflows/publish.yml)
[![Docs](https://github.com/HandyS11/DotnetTokenKiller/actions/workflows/doc-publish.yml/badge.svg)](https://handys11.github.io/DotnetTokenKiller/)

![.NET](https://img.shields.io/badge/.NET-10-512BD4)
[![License](https://img.shields.io/github/license/HandyS11/DotnetTokenKiller)](./LICENSE)
[![codecov](https://codecov.io/github/HandyS11/DotnetTokenKiller/graph/badge.svg?token=AP66I96X3E)](https://codecov.io/github/HandyS11/DotnetTokenKiller)
[![Mutation testing badge](https://img.shields.io/endpoint?style=flat&url=https%3A%2F%2Fbadge-api.stryker-mutator.io%2Fgithub.com%2FHandyS11%2FDotnetTokenKiller%2Fdevelop)](https://dashboard.stryker-mutator.io/reports/github.com/HandyS11/DotnetTokenKiller/develop)

[![DotnetTokenKiller NuGet](https://img.shields.io/nuget/v/DotnetTokenKiller?label=NuGet&logo=nuget)](https://www.nuget.org/packages/DotnetTokenKiller)
[![DotnetTokenKiller Downloads](https://img.shields.io/nuget/dt/DotnetTokenKiller?label=downloads&logo=nuget)](https://www.nuget.org/packages/DotnetTokenKiller)

[Getting Started](https://handys11.github.io/DotnetTokenKiller/articles/getting-started.html) ·
[Documentation](https://handys11.github.io/DotnetTokenKiller/) ·
[Samples](./samples/README.md) ·
[Changelog](./CHANGELOG.md)

</div>

## The Problem

When AI coding agents run `dotnet build` or `dotnet test`, the output is packed with noise — SDK banners, MSBuild
headers, progress indicators, ANSI escape codes, duplicate messages, and framework internals. A typical `dotnet test`
run can produce **200+ lines** where only 5–10 actually matter. Every extra line burns tokens, inflates cost, and
wastes precious context window space.

<details>
<summary><strong>Example: 14 lines of raw <code>dotnet test</code> output → 5 lines with dtk</strong></summary>

**Raw** (`dotnet test samples/SampleApp.Tests/SampleApp.Tests.csproj`) — exit code 1

```sh
  Determining projects to restore...
  All projects are up-to-date for restore.
  SampleApp.Tests -> /repo/samples/SampleApp.Tests/bin/Debug/net10.0/SampleApp.Tests.dll
Test run for /repo/samples/SampleApp.Tests/bin/Debug/net10.0/SampleApp.Tests.dll (.NETCoreApp,Version=v10.0)
A total of 1 test files matched the specified pattern.
  Failed SampleApp.Tests.IntentionallyFailingTests.AlwaysFails [2 ms]
  Error Message:
   Intentional failure
  Stack Trace:
     at SampleApp.Tests.IntentionallyFailingTests.AlwaysFails() in /repo/samples/SampleApp.Tests/IntentionallyFailingTests.cs:line 8
   at System.Reflection.MethodBaseInvoker.InterpretedInvoke_Method(Object obj, IntPtr* args)
   at System.Reflection.MethodBaseInvoker.InvokeWithNoArgs(Object obj, BindingFlags invokeAttr)

Failed!  - Failed:     1, Passed:     3, Skipped:     0, Total:     4, Duration: 26 ms - SampleApp.Tests.dll (net10.0)
[xUnit.net 00:00:00.15]     SampleApp.Tests.IntentionallyFailingTests.AlwaysFails [FAIL]
```

**dtk** (`dtk dotnet test samples/SampleApp.Tests/SampleApp.Tests.csproj`)

```sh
FAILURES (1):
  SampleApp.Tests.IntentionallyFailingTests.AlwaysFails [2 ms]
    Intentional failure
    at samples/SampleApp.Tests/IntentionallyFailingTests.cs:line 8
✗ dotnet test: 1 failed, 3 passed (1 project, 0.03s)
```

</details>

DTK strips all the noise and returns a compact, signal-only result. Fewer tokens in means lower cost and less
context consumed.

## Features at a Glance

- **Build filtering** — strips MSBuild noise, keeps only errors, warnings, and a compact summary (~78% of dotnet's output removed)
- **Test filtering** — removes adapter banners, license warnings, and reflection stack frames (~84% of dotnet's output removed)
- **Restore/Clean filtering** — condenses output to essentials (~47–98% of dotnet's output removed)
- **Format filtering** — groups violations by file and code, with workspace-relative paths and the verdict on the last line
- **`list package` filtering** — collapses per-TFM duplication across plain, `--outdated`,
  `--deprecated`, and `--vulnerable` (~80.9% of dotnet's output removed)
- **Publish/Pack filtering** — the build's error/warning summary, plus the publish directories or
  created packages on success
- **`tool restore`, `ef`, Stryker and `jb cleanupcode` filtering** — one line of restored tools; EF Core results without
  the build and log noise; the mutation score with its survivors; the files ReSharper's cleanup actually changed
- **Evidence and size options** — `--tee <path>` keeps the raw output, `--max-lines N` caps the report, and on tests
  `--names`, `--show-output` and `--fail-on-empty`
- **Pipe mode** — `dtk pipe <subcommand>` filters output dtk did not produce: CI logs, or any
  invocation the hook missed (localized test output is
  recognised and pointed to its remedy)
- **Log retrieval** — `dtk log` returns a previous run's full output instead of re-running the build
- **Filter coverage** — `dtk gain --coverage` ranks every command by unfiltered tokens at stake, so
  the next filter is chosen from data
- **17 AI agent integrations** — Claude Code, GitHub Copilot, GitHub Copilot CLI, Gemini CLI, Codex CLI, OpenCode, Antigravity CLI, pi, oh-my-pi, Cursor, Devin (formerly Windsurf), Factory Droid, Crush, Kilo Code, Amp, Aider, JetBrains AI
- **Token analytics** — tracks per-command savings over time with `dtk gain`
- **Self-diagnostics** — `dtk doctor` validates your setup, including feeding a sample payload
  through your installed hook to prove it still fires
- **Shell completion** — bash, zsh, fish, and PowerShell
- **Log teeing** — optionally saves raw output to disk for post-mortem inspection

## Installation

```sh
# Requires .NET 10 SDK (https://dotnet.microsoft.com/download) — full SDK, not just runtime
dotnet tool install -g DotnetTokenKiller
```

On Linux (x64 and arm64, glibc 2.27 or later, or musl as on Alpine) and macOS on Apple silicon, this installs
a natively compiled `dtk` that starts in milliseconds and needs no .NET runtime to run; on Linux it needs ICU
(`libicu`, or `icu-libs` on Alpine), as .NET does. On Windows x64 it installs the same natively compiled
`dtk.exe` as the command (Windows 10 1903 or later, whose own SQLite and ICU it uses), packaged as the tool's
shim because the SDK writes a `dtk.cmd` batch file for a native tool, which Git Bash cannot run and cmd
re-parses; `dotnet tool run dtk`, tool manifests and `dnx` run the package's managed build on the .NET 10
runtime instead. Windows arm64 and every other platform get the framework-dependent build, which runs on the
.NET 10 runtime. The same command, `dotnet tool update`, tool manifests and `dnx` all pick the right package
for the machine.

The framework-dependent build records runs on any glibc, but `dtk gain` cannot report them on glibc
older than 2.34, because its SQLite library needs GLIBC_2.34
([ericsink/SQLitePCL.raw#674](https://github.com/ericsink/SQLitePCL.raw/issues/674)); filtering
and recording still work, and the records are reported once the tool runs on a newer glibc. Only Linux
architectures without a native package (32-bit ARM, for example) get that build.

To update an existing installation:

```sh
dotnet tool update -g DotnetTokenKiller
```

To uninstall, first remove each AI agent integration you installed with `dtk init` — otherwise the agent's hook
keeps calling a `dtk` that is no longer there — then the tool:

```sh
dtk init claude --uninstall             # add --global for an integration installed with --global
dotnet tool uninstall -g DotnetTokenKiller
```

`--uninstall` removes only dtk's own entries, sections and generated files — including those an older dtk wrote — and
keeps any file you edited since dtk wrote it; see [AI Agent Setup](docs/articles/ai-agent-setup.md#uninstalling).

## Usage

Prefix any supported `dotnet` command with `dtk`:

```sh
dtk dotnet build
dtk dotnet test --filter "Category=Unit"
dtk dotnet restore
dtk dotnet clean
dtk dotnet format
dtk dotnet format --verify-no-changes
dtk dotnet list package --outdated
dtk dotnet publish -c Release
dtk dotnet pack
dtk dotnet tool restore
dtk dotnet ef migrations add <Name>
dtk dotnet stryker
dtk dotnet jb cleanupcode <solution>
```

Unknown subcommands pass through to `dotnet` unchanged, as do `dotnet publish --interactive`,
`dotnet pack --interactive` and `dotnet tool restore --interactive`, which keep the terminal so a credential provider
can prompt, `dotnet ef database drop` without `-f`, which asks for confirmation, a tool's own `--help`, and the runs
whose output a program reads: `dotnet list package --format json`, MSBuild's `-getProperty`, `-getItem` and
`-getTargetResult`, and `dotnet ef` with `--json` or a `migrations script` without `-o`.

### Options

Two options work on every filtered subcommand, and three more on `test`:

```sh
dtk dotnet test --tee raw.log              # keep the raw output as evidence
dtk dotnet build --max-lines 40             # cap the filtered report; the status line is never cut
dtk dotnet test --names                     # list the tests that passed, by class
dtk dotnet test --show-output               # add a failing test's console output
dtk dotnet test --filter Name~X --fail-on-empty   # exit 8 when no test matched
```

On `ef`, `stryker` and `jb cleanupcode` every short option and `--verbose`, `--quiet` and `--help` belong to the tool.
See the [usage guide](docs/articles/usage.md) for each option.

### Filtering output dtk did not produce

`dtk pipe` applies a filter to output on stdin — CI logs, or any invocation the hook missed.

```bash
# Accurate verdict: the producing command's exit code is passed explicitly.
dotnet build > build.log 2>&1; dtk pipe build --exit-code $? < build.log

# Convenient form. Bash cannot give a pipeline's right-hand side its predecessor's
# status, so without --exit-code a clean log reads as success.
dotnet build 2>&1 | dtk pipe build

dotnet list package --outdated 2>&1 | dtk pipe list package
```

`dtk pipe` exits with whatever `--exit-code` it was given, so a CI step wrapping a failed build
still fails. Piped runs are tracked separately from runs dtk executed itself — see the `Source`
column in `dtk gain --coverage`.

Without `--exit-code`, `dtk pipe test` does not print `✓` over a log whose summary declares
failed tests, or that shows failed tests or MSBuild's compile errors with their `[project]`
suffix; it lists them and ends with `⚠ dotnet test: 12 failed, 9 passed (…)`. A log whose own
verdict is not a pass (`Test run summary: Failed!`, `Test Run Failed.`, an aborted run) and that
lists no failed test is shown as its tail under `⚠`. A terminal-logger log prints its errors
without that suffix, and they are not recognised. `dtk pipe` still exits 0 then; `--exit-code $?`
is what gives an exact verdict, `✗` and a failing status. A summary that declares failed tests
overrules `--exit-code 0` too.

### `dtk log` — get a previous run's full output back

When the filtered output is not enough, retrieve what was captured instead of re-running the build.

```bash
dtk log                  # newest log for this project: last 100 lines
dtk log build            # newest build log for this project
dtk log --list           # what is available
dtk log --index 3        # the 3rd newest
dtk log --lines 300      # a wider window
dtk log --full           # everything
dtk log --all            # include other projects
dtk log test --filtered  # the newest test run, filtered again
```

Logs are written by the tee feature, which defaults to `tee.mode = Failures`: the latest run of each kind
(build, test, …) in each project is always saved, so `dtk log` never shows an older run as the latest, and
older runs are kept only when they failed with at least 500 bytes of output. Use
`dtk config set tee.mode Always` to keep older passing runs too. Logs written by dtk 0.6.0 or earlier have no
project metadata and appear only under `--all`.

A run that dtk did not finish — because dtk itself was killed outright, or you pressed Ctrl-C twice —
still leaves a log. `dtk log` shows it with `incomplete` in place of an exit code and a note saying
the output ends where dtk was killed. A single Ctrl-C (or SIGTERM on Linux and macOS) lets dtk stop
`dotnet` and finish the log (see [Interrupting a run](https://handys11.github.io/DotnetTokenKiller/articles/usage.html#interrupting-a-run)).

A log that hit `tee.maxFileSizeBytes` stops growing but stays readable: the body ends with a
`[dtk: output truncated at <N> bytes]` marker, and `dtk log` shows a note that the output was
truncated.

Passthrough subcommands dtk measures but does not filter (`msbuild`, `ef migrations`, and similar)
are tee'd like any other run. Interactive passthrough (`run`, `watch`) stays attached to the
terminal and is not tee'd, so `dtk log` will not find it.

## AI Agent Setup

Install integration artifacts with one command. **Installing globally is the recommended way to set
dtk up** — do it once and every project your agent touches picks it up automatically, with no
per-repo setup.

### Recommended: install globally

For the providers with a home config, add `--global` (`-g`) to install into your home directory so
the integration applies across **all** projects:

```sh
dtk init claude      --global   # ~/.claude
dtk init gemini      --global   # ~/.gemini
dtk init codex       --global   # ~/.codex, ~/.agents/skills
dtk init opencode    --global   # ~/.config/opencode, ~/.agents/skills
dtk init antigravity --global   # ~/.gemini/config, ~/.gemini/GEMINI.md
dtk init pi          --global   # ~/.pi/agent, ~/.agents/skills
dtk init oh-my-pi    --global   # ~/.omp/agent, ~/.agents/skills
dtk init aider       --global   # ~/.aider.conf.yml
dtk init copilot-cli --global   # ~/.copilot/hooks
dtk init cursor      --global   # ~/.cursor/hooks.json (hook only)
dtk init devin       --global   # ~/.config/devin/config.json, global_rules.md
dtk init droid       --global   # ~/.factory, ~/.agents/skills
dtk init crush       --global   # ~/.config/crush, ~/.agents/skills
dtk init kilo        --global   # ~/.config/kilo, ~/.agents/skills
dtk init amp         --global   # ~/.config/amp, ~/.agents/skills
```

Run this once per machine and you're done — new projects need no extra setup. `--global` is supported
for **claude**, **gemini**, **codex**, **opencode**, **antigravity**, **pi**, **oh-my-pi**, **aider**, **copilot-cli**, **cursor**, **devin**, **droid**, **crush**, **kilo**, and **amp** (the providers with a home config).

### Per-project install

For the other providers — or when you want dtk scoped to a single repository — run
`dtk init <provider>` inside the project (without `--global`):

| Provider               | Command                     | What it creates                                            |
|------------------------|-----------------------------|------------------------------------------------------------|
| **Claude Code**        | `dtk init claude`      | Skill file, `dtk hook claude` for PreToolUse (the rewrite) and SessionStart/SubagentStart (dtk's rules for every agent in a .NET project), settings merge |
| **GitHub Copilot**     | `dtk init copilot`     | Section in `.github/copilot-instructions.md`               |
| **GitHub Copilot CLI** | `dtk init copilot-cli` | preToolUse hook in .github/hooks/ running dtk hook copilot-cli + instructions section |
| **Gemini CLI**         | `dtk init gemini`      | BeforeTool hook running dtk hook gemini, settings merge, GEMINI.md section |
| **Codex CLI**          | `dtk init codex`       | PreToolUse hook in .codex/hooks.json running dtk hook codex, AGENTS.md section, skill (approve it under /hooks) |
| **OpenCode**           | `dtk init opencode`    | .opencode/plugins/dtk.js running dtk hook opencode, AGENTS.md section, skill |
| **Antigravity CLI**    | `dtk init antigravity` | PreToolUse hook group in .agents/hooks.json running dtk hook antigravity, AGENTS.md section, skill |
| **pi**                 | `dtk init pi`          | .pi/extensions/dtk.js running dtk hook pi, AGENTS.md section, skill |
| **oh-my-pi**           | `dtk init oh-my-pi`    | .omp/extensions/dtk.js running dtk hook oh-my-pi, AGENTS.md section, skill |
| **Cursor**             | `dtk init cursor`      | `.cursor/rules/dtk.mdc`, `.cursor/hooks.json` (`--global`: `~/.cursor/hooks.json`) |
| **Devin** (Windsurf)   | `dtk init devin`       | `.devin/rules/dtk.md`, `.devin/hooks.v1.json` (`--global`: `~/.config/devin/config.json`, `global_rules.md`) |
| **Factory Droid**      | `dtk init droid`       | `AGENTS.md`, `.agents/skills/…`, `.factory/hooks.json` (or `settings.json`) (`--global`: `~/.factory/`) |
| **Crush**              | `dtk init crush`       | `AGENTS.md`, `.agents/skills/…`, `.crushrc` section (`--global`: `~/.config/crush/crushrc`, `CRUSH.md`) |
| **Kilo Code**          | `dtk init kilo`        | `AGENTS.md`, `.agents/skills/…`, `.kilo/plugin/dtk.js` (`--global`: `~/.config/kilo/`) |
| **Amp**                | `dtk init amp`         | `AGENTS.md`, `.agents/skills/…`, `.amp/plugins/dtk.js` (`--global`: `~/.config/amp/`) |
| **Aider**              | `dtk init aider`       | Instructions file, `.aider.conf.yml` section               |
| **JetBrains AI**       | `dtk init jetbrains`   | Section in `.junie/guidelines.md`                          |

`dtk integrate` still works as an alias of `dtk init`. The hooks run `dtk` itself, so they need nothing
else on `PATH` — no Python, no `jq`. Re-running `dtk init <provider>` on a project set up by an older dtk
replaces its Python hook registration and deletes the `dotnet-to-dtk.py` script dtk wrote there.

`copilot` and `jetbrains` are repository-scoped and have no global mode.
`windsurf` is an alias of `devin`.
`copilot-cli` is distinct from `copilot` (instruction-only, Copilot IDE) and supports `--global`.
`--global` cannot be combined with `--dir`.

All commands are idempotent — re-running is safe. Pass `--force` to refresh existing files.

On machines that also run the rtk hook, `dtk init claude` automatically excludes `dotnet` from rtk so the two proxies don't both rewrite `dotnet` commands. Under Claude Code, a command rtk's hook and dtk's hook would
both rewrite (`git status && dotnet build`) is refused with the merged command, which the agent re-sends; see
[Running beside rtk](https://handys11.github.io/DotnetTokenKiller/articles/ai-agent-setup.html#running-beside-rtk),
which also covers the permission rules that needs.

See [AI Agent Setup](https://handys11.github.io/DotnetTokenKiller/articles/ai-agent-setup.html) for per-provider details
and manual installation steps.

## Token Savings Analytics

```sh
dtk gain               # last 30 days
dtk gain --days 7
dtk gain --project     # current project only
dtk gain --json
dtk gain --coverage    # report which commands run unfiltered, ranked by tokens at stake
```

Example:

```sh
DTK Token Savings (Global Scope)
════════════════════════════════════════════════════════════

Total commands:    4645
dotnet printed:    5.2M
Read without dtk:  3.7M
Read with dtk:     453.2K
Tokens saved:      3.2M (87.6%)
Typical run:       285 → 19 tokens (median)
Total exec time:   21h21m (avg 16.5s)
Efficiency meter: █████████████████████░░░ 87.6%
Read without dtk is estimated for 4645 of 4645 runs: they have no recorded baseline.

By Command
───────────────────────────────────────────────────────────────────────────────────────────
 Command                 Runs   Without Tool   Used by Tool    Saved   Saved%   Impact
───────────────────────────────────────────────────────────────────────────────────────────
 build (ok)               682         366.7K          48.5K   318.2K    86.8%   ███░░░░░░░
 build (fail)             229         232.9K          29.4K   203.5K    87.4%   ██░░░░░░░░

 ef database (ok)           3           2.2K            100     2.1K    95.4%   █░░░░░░░░░

 ef migrations (ok)        10            325            274       51    15.7%   █░░░░░░░░░
 ef migrations (fail)       5            234            302      -68        —   ░░░░░░░░░░

 format (ok)              144              0           1.4K    -1.4K        —   ░░░░░░░░░░
 format (fail)             12          16.9K           2.3K    14.7K    86.6%   █░░░░░░░░░

 jb cleanupcode (ok)      199           1.0M           7.1K     1.0M    99.3%   ██████████
 jb cleanupcode (fail)      1            185             79      106    57.3%   █░░░░░░░░░

 pack (ok)                  2            231             58      173    74.9%   █░░░░░░░░░
 pack (fail)                1             72             79       -7        —   ░░░░░░░░░░

 publish (ok)               4           1.7K            370     1.4K    78.8%   █░░░░░░░░░

 restore (ok)               5           3.2K             68     3.1K    97.9%   █░░░░░░░░░

 stryker (ok)              11           8.5K           1.1K     7.4K    87.1%   █░░░░░░░░░
 stryker (fail)             2           2.2K            134     2.1K    94.0%   █░░░░░░░░░

 test (ok)               2190         696.4K          60.5K   635.9K    91.3%   ██████░░░░
 test (fail)             1090           1.3M         299.7K     1.0M    77.0%   ██████████

 tool restore (ok)         53           6.8K           1.6K     5.2K    76.6%   █░░░░░░░░░
 tool restore (fail)        2             86            110      -24        —   ░░░░░░░░░░
───────────────────────────────────────────────────────────────────────────────────────────
```

The sample comes from a database recorded before baselines existed, so every run is estimated. See [Raw output and what a reader receives](https://handys11.github.io/DotnetTokenKiller/articles/token-analytics.html#raw-output-and-what-a-reader-receives) for what each line means.

To reset tracking data: `dtk reset` (or `dtk reset --force` to skip confirmation).

### Filter Coverage

`dtk gain --coverage` reports which commands run unfiltered (no filter exists, the run bypassed it,
or the filter degraded to a fallback), ranked by how many raw tokens are at stake — a punch list
for where the next filter would pay off most. It composes with `--days`, `--project`, `--command`, and `--json`,
but not with `--export`.

Example:

```sh
DTK Filter Coverage (Global Scope)
════════════════════════════════════════════════════════════

Total runs:        2049
Unfiltered tokens: 48.0K

╭─────────┬──────────────────────┬──────┬────────────╮
│ Command │ Outcome              │ Runs │ Raw tokens │
├─────────┼──────────────────────┼──────┼────────────┤
│ build   │ Filtered             │  435 │     442.3K │
│ publish │ PassthroughMeasured  │    4 │      48.0K │
╰─────────┴──────────────────────┴──────┴────────────╯
```

## Diagnostics

```sh
$ dtk doctor
  ✔  dotnet SDK: Found dotnet 10.0.100
  ✔  config file: Loaded successfully (or using defaults)
  ✔  tracking database: Found at ~/.local/share/dtk/tracking.db
  ✔  tee directory: Writable at /tmp/dtk
  ✔  claude hook (project): installed, registered, up to date
  ✔  claude hook probe (project): rewrites all 6 subcommands

All checks passed.
```

The probe runs your installed hook script through the interpreter your `settings.json` actually
names, feeding it a command that exercises every subcommand dtk filters. A hook left over from an
older dtk fails here, naming the subcommands it no longer rewrites and the command that fixes it.

Checks dotnet SDK, config file, tracking database, tee directory, and every installed hook. Exits `1` if any check fails.

## Configuration

Manage settings via CLI or edit `~/.config/dtk/config.json` directly:

```sh
dtk config show                              # display all current values
dtk config set tracking.enabled false
dtk config set tracking.retentionDays 30
dtk config set display.emoji false
dtk config set tee.mode Always
```

Supported keys: `tracking.enabled`, `tracking.retentionDays`, `tracking.dbPath`, `tracking.tokenizer`,
`display.emoji`, `tee.mode`, `tee.directory`, `tee.maxFiles`, `tee.maxFileSizeBytes`.

See [Configuration](https://handys11.github.io/DotnetTokenKiller/articles/configuration.html) for defaults, valid
values, and the full JSON schema.

## Shell Completion

**bash** — write to a dedicated file (preferred) or to the system-wide completions directory:

```sh
dtk completion bash > ~/.bash_completion
# or system-wide:
dtk completion bash > /etc/bash_completion.d/dtk
```

**zsh** — the script must live in `$fpath`, not be sourced inline:

```sh
mkdir -p ~/.zfunc && dtk completion zsh > ~/.zfunc/_dtk
```

Then add these two lines to `~/.zshrc` (before any existing `compinit` call):

```sh
fpath=(~/.zfunc $fpath)
autoload -Uz compinit && compinit
```

**fish**

```sh
dtk completion fish > ~/.config/fish/completions/dtk.fish
```

**PowerShell**

```pwsh
dtk completion powershell >> $PROFILE
```

## Log Files

DTK saves raw command output to disk for failed runs, and for the latest run of each kind, by default
(`tee.mode = failures`). Pass `--show-log` to print the log path after any run:

```sh
dtk dotnet test --show-log
```

## Inspiration

Inspired by [rtk](https://github.com/rtk-ai/rtk). DTK takes the same idea — filtering noisy CLI output for AI
agents — and rebuilds it natively in .NET with per-command filters, a richer feature set (token analytics, shell
completion, multi-agent integration), and first-class support for the full `dotnet` CLI surface.

## Documentation

For more details see the [full documentation](https://handys11.github.io/DotnetTokenKiller/).
