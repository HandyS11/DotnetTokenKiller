# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project Purpose

DotnetTokenKiller is a .NET CLI proxy that reduces LLM token usage through dotnet commands.

## Commands

Use `dtk` instead of raw `dotnet` for build, test, restore, clean, format, list package, publish, and pack to reduce
token usage. The repository registers no hook of its own; `dtk init claude --global` (dtk 0.8.0 or later) installs
one that rewrites these commands.

```bash
# Build
dtk dotnet build DotnetTokenKiller.slnx

# Run tests
dtk dotnet test DotnetTokenKiller.slnx

# Run a single test
dtk dotnet test --filter "FullyQualifiedName~TestClassName.TestMethodName"

# Format code
dtk dotnet format DotnetTokenKiller.slnx --no-restore

# Verify formatting without making changes
dtk dotnet format DotnetTokenKiller.slnx --no-restore --verify-no-changes

# Inspect package references with filtered output
dtk dotnet list package --outdated

# Run the benchmark suite (Release only; the full run takes tens of minutes)
dotnet run -c Release --project benchmarks/DotnetTokenKiller.Benchmarks -- --filter '*FilterBenchmarks*'

# Measure the end-to-end cold-start cost of the Release build (piped, and wrapping a fake dotnet, the
# fourth scenario printing a 1024 KB generated log; ~4 min, Linux/macOS). It carries the AOT feature
# switches (PublishAot=true in the csproj), so it is neither the shipped `any` fallback nor the AOT
# binary; for those, pass an installed tool's binary path to `cold-start`. `--state-dir <dir>` puts the
# hermetic state (and its tracking database) on a real disk instead of the temp root's default tmpfs.
dotnet build src/DotnetTokenKiller.Cli -c Release
dotnet run -c Release --project benchmarks/DotnetTokenKiller.Benchmarks -- cold-start [dtk] [--state-dir <dir>]

# Measure the one-time tiktoken vocabulary load (one fresh process per sample, ~10s)
dotnet run -c Release --project benchmarks/DotnetTokenKiller.Benchmarks -- tokenizer-load

# Publish the CLI as Native AOT for this machine (linux-x64 here; the native compile cannot cross OSes).
# Without a sysroot the binary needs this machine's glibc; the shipped packs use eng/aot/pack-linux.sh.
dotnet publish src/DotnetTokenKiller.Cli -c Release -r linux-x64 -o artifacts/aot

# Pack the tool as CI does. Linux RIDs pack in Docker, in Microsoft's cross-build image for the RID (~7 GB
# each); osx-arm64 packs natively with `dotnet pack -r osx-arm64 -p:IncludeSymbols=false`. A plain
# `dotnet pack` builds only the pointer; IncludeSymbols=true breaks the pointer and RID packs.
sh eng/aot/pack-linux.sh linux-x64 0.0.0-local artifacts/aot/feed artifacts/aot/pack-linux-x64.log
dotnet pack src/DotnetTokenKiller.Cli -c Release -p:IncludeSymbols=false -o artifacts/feed
dotnet pack src/DotnetTokenKiller.Cli -c Release -r any -p:PublishAot=false -o artifacts/feed

# Pack and test the Windows x64 package (Git Bash on Windows; needs the MSVC toolset for the AOT compile).
sh eng/aot/pack-windows.sh 0.0.0-local artifacts/aot/feed artifacts/aot/win-x64 artifacts/aot/pack-win-x64.log
sh eng/aot/test-windows.sh 0.0.0-local artifacts/aot/feed artifacts/aot/tools/win-x64 --compare-any

# Check a glibc package's floor, install and test a packed RID package (musl: put
# `--image mcr.microsoft.com/dotnet/sdk:10.0-alpine` first), and smoke-test the installed tool on Rocky Linux 8
sh eng/aot/check-glibc-floor.sh artifacts/aot/feed/DotnetTokenKiller.linux-x64.0.0.0-local.nupkg
sh eng/aot/test-package.sh linux-x64 0.0.0-local artifacts/aot/feed artifacts/aot/pack-linux-x64.log artifacts/aot/tools/linux-x64
sh eng/aot/smoke-old-glibc.sh artifacts/aot/tools/linux-x64

# Compare an AOT binary with the JIT build, and check a pack log's trim/AOT warnings (skipped unless set)
DTK_AOT_BINARY=/abs/path/to/dtk DTK_AOT_PACK_LOG=/abs/path/to/pack.log dtk dotnet test tests/DotnetTokenKiller.Cli.IntegrationTests --filter "FullyQualifiedName~DotnetTokenKiller.Cli.IntegrationTests.Aot"

# Regenerate the savings baseline after intentionally changing a filter
dotnet run -c Release --project benchmarks/DotnetTokenKiller.Benchmarks -- update-baseline

# Inspect code quality with ReSharper CLT (jb is a local dotnet tool)
jb inspectcode DotnetTokenKiller.slnx --output=artifacts/inspectcode.xml --format=Xml

# Apply ReSharper cleanup (reformat + syntax style) — run after build
jb cleanupcode DotnetTokenKiller.slnx --profile="Built-in: Reformat & Apply Syntax Style"
```

`dotnet publish` and `dotnet pack` share `MsBuildDiagnosticReport` — the same error/warning summary `dotnet build`
uses — via `DotnetPublishFilter`/`DotnetPackFilter`, which each add their own success line (`project -> publish dir`,
`Successfully created package '…'`); a clean run says `0 errors, 0 warnings` only when MSBuild's summary declared both
counts (`MsBuildDiagnosticReport.DeclaresCounts`; `dotnet build` prints it, publish and pack only with `-clp:Summary`), and a passing `test` that built projects adds ` · 0 build warnings`
(`BuiltProjectCount`). Either run with `--interactive` (used to prompt for private-feed credentials) is
passed through unfiltered with the terminal attached, never captured, via `PassthroughSubcommands.IsInteractiveFilteredRun`.
`PassthroughSubcommands.IsMachineReadableRun` (`list package --format json`; MSBuild's `-getProperty`, `-getItem` and
`-getTargetResult` on build, test, restore, clean, publish and pack) takes the same route, so a reader gets dotnet's own
bytes; `ArgumentPreprocessor.PassthroughArguments` drops dtk's output options from any filtered subcommand that gets
there, as `DTK_RAW=1` does.

`dtk init copilot-cli` (alias `dtk integrate`) installs a GitHub Copilot CLI `preToolUse` hook (`.github/hooks/`)
that runs `dtk hook copilot-cli`, rewriting `dotnet …` to `dtk dotnet …`. Supports `--global` (`~/.copilot/hooks/`).
Distinct from `dtk init copilot` (instruction-only, Copilot IDE). Every hook is `dtk hook <provider>`; the rewrite
(`DotnetCommandRewriter.RunsHereWithTheSamePath`) prefixes a `dotnet` only behind assignments, shell keywords and
`env`/`time`/`timeout`/`nice`/`nohup`/`exec` with arguments it knows, never behind another word (`$D`, `echo`, `ssh`,
`sudo`), which may not run it here or with the same `PATH`, and never when its output goes to a text filter or a file
(`SendsOutputToATextFilterOrFile`: `| grep`/`rg`/`awk`/`sed`/`cut`, `> x.log`), which expects MSBuild's lines;
`| tee` is still rewritten; `| tail -N` and `| head -N` (also `-n N`, `-nN`, `--lines N`, `--lines=N`, a positive N, last
in its pipeline) become `--max-lines N` with the pipe dropped (`TryTurnTailIntoMaxLines`), so the command then exits with
dotnet's code, not `tail`'s; under Claude Code an explicit `dtk dotnet … | tail -N` (or `dtk <sub> … | tail -N`) is
converted too, never with `DTK_RAW` on. The pipe stays for any other `tail`/`head` operand or pipeline, a command that already
has `--max-lines`, `--vv` or `--interactive`, a substitution in its arguments, or a run dtk passes through unfiltered
(`PassthroughSubcommands.IsUnfilteredRun`). The Copilot CLI hook's reply's
`permissionDecision: "allow"` is gated by `DotnetCommandRewriter.IsSimpleCommand`, which must stay fail-closed: any
command substitution (`$(`, backticks), heredoc, or unquoted chaining character makes it return `false` (`"ask"`)
rather than guess a command is safe. `IsAutoApprovable` (also Cursor's gate, which rewrites only auto-approvable
commands) is stricter still: it returns `false` for a `--tee` in any quoting, since an auto-approved `--tee <path>`
would let the hook approve a file write; for any newline or carriage return, quoted or not, since a backslash-newline
continuation (`--te\`, newline, `e`) reaches dtk as `--tee` and turns `build\`, newline, `-server` into
`build-server`; and for a brace, parameter or glob expansion — a `$` outside single quotes, an unquoted `*`, `?` or
`[`, or any `{` — because `--te$9e` defeats any narrower rule. A word-initial `~` is not refused: tilde expansion
cannot yield `--tee` without control of `HOME`. Such commands stay plain `dotnet` under Cursor and get `"ask"` under
Copilot CLI. The new subcommands (`tool restore`, `ef`, `stryker`, `jb cleanupcode`)
are rewritten but never in `AutoApprovableSubcommands`.

`dtk init claude` also registers `dtk hook claude` for `SessionStart` (`startup|clear|compact`) and `SubagentStart`.
`HookPayloads.ReplyToClaude` answers only those two event names, with `IntegrationInstructions.AgentRules` as
`additionalContext`, when `DotnetProjectDetector` (bounded: the directory and its parents, then two levels below, 2,000
entries) finds a .NET project or the project in `CLAUDE_PROJECT_DIR` registers the hook in its own
`.claude/settings.json`; every other payload keeps the rewrite path, and one carrying `cursor_version` (Cursor running
Claude Code's hooks) gets Cursor's schema instead. `ClaudeCodeIntegrator` checks the two registrations for doctor
(`IHookApprovalInspector`), and `HookHealthChecker` probes the reply. The skill is the on-demand reference, triggered by
the options the rules leave out; the rules also lead every other harness's instructions (`AgentRuleBullets`).

Claude Code runs every matching `PreToolUse` hook in parallel and applies only one `updatedInput`, so a command both
rtk's and dtk's hooks rewrite (`git status && dotnet build`, even with rtk's `dotnet` exclusion) loses one rewrite.
`RtkRewriteRace` makes `dtk hook claude` answer `permissionDecision: "deny"` instead, the merged command in the
reason, so the agent re-sends it. Only a `PreToolUse`/`Bash` payload without `cursor_version` gets it, and only when
dtk rewrote the command, rtk's `hook claude` is registered in the user's or the project's Claude settings (`RtkPeer`)
and rtk would rewrite it too. rtk is asked through `ProcessRtkRewriter` (`rtk rewrite`, no shell, 2 s, refused when
a `.cmd`/`.bat` on Windows), and every failure fails open to the plain rewrite; the refusal is sent only when the merged
command is stable under both rewrites. `dtk doctor`'s rtk check probes the installed hook with
`git status && dotnet build`. A live gate (Claude Code 2.1.332, rtk 0.43) confirmed the deny wins and the agent re-sends;
in default permission mode the re-sent `rtk …`/`dtk dotnet …` commands need allow rules for the prefixed forms, never
`Bash(rtk:*)` (it allows `rtk run <anything>`).

dtk's own options are `--tee <path>`, `--max-lines <n>` (value options: `ArgumentPreprocessor` moves the value with
its flag ahead of the inserted `--`, and a missing value, or a `--max-lines` whose next token is not an integer, is a
`dtk:` usage error) and, on `test` and `pipe test` only, `--names`, `--show-output` and `--fail-on-empty` (a usage
error elsewhere). They are read only on filtered subcommands and `dtk pipe`; any other subcommand, `dotnet tool run x
--tee y` included, gets its arguments verbatim. A filtered run passed through anyway (`DTK_RAW=1`, `--interactive`,
machine-readable) refuses `--tee` and `--fail-on-empty` (exit 1 before the child starts) and drops the display
options with a stderr warning. `--tee` is `IRawOutputCopy`: created or truncated before the child starts (an existing
file keeps its mode, a new one is owner-only on POSIX), failing the run before it starts when it cannot be created,
and a secondary writer, so a mid-run failure only adds a `⚠ --tee:` line. `--max-lines` is `OutputCap`, applied last in
`FilteredOutputPipeline`, which never counts the status line; `FilterContext.MaxLines` lets `DotnetTestFilter` list a failing
run's failures one line each (`FAILURES (N), one line each:`) when `OutputCap` would cut it. The cap footer names
`dtk log <slug> --filtered`, or plain `dtk log` for a fallback, a faulted filter or `DotnetSubcommands.NotRefilterableFromLog`
(`stryker`, `jb cleanupcode`: they read a snapshot or a report file the log lacks). `CapFooterTarget` always names a
command that prints what was cut: a test run's target carries its `--names`/`--show-output`; a `FromSavedLog` request's
is `rerun without --max-lines`, whatever `--index`/`--all` it used; a `FilterResult.Condensed` listing (set only when a
first rendering wrote a failure listing) that `OutputCap` did not cut gets `… one line per failure (<target>)` in the
footer's place, uncounted. `dtk log <slug> --filtered` is
`LogRefilterUseCase`: the log's own exit code and arguments, a `Pipe`-source record, no tee log. `LogCommand` takes
the filter from the entry's file slug, and only the arguments from the header's command line (none if it cannot be
split again, as with a target holding a space). `--fail-on-empty` makes the run exit 8 (the filter
reports the verdict in its `FilterResult`; the exit code is settled once, before the tee log header and the tracked
`Success`), and fails closed: a zero-exit run whose output dtk cannot read (raw-tail fallback, faulted filter, or
localized output, which `DotnetTestFilter` reports as no test matched) also exits 8; an MTP all-skipped session is reported `⚠ … no test ran (exit 8)`, not as empty. `--names` injects
`--logger "console;verbosity=normal"` (VSTest) or `--output Detailed` (MTP) only when `GlobalJsonTestRunnerDetector`
knows the runner, and lists one test per line, indented under its class. `--show-output` is not named `--output`,
which dotnet owns. `DotnetTestFilter` lists failures sharing a message and location (and output, under
`--show-output`) once as `N failed the same way: A, B +d more`, largest group first; a failure without a `SourceRef` is never
grouped, a group names every test when the run has at most `MaxFailures` failures (else the first three and `+d more`), and `MaxFailures` counts entries. A fallback status line names `dotnet <subcommand>` only, and the jb filter
keeps ReSharper's `Unable to find target solution file …` line.

On `ef migrations`, `ef database`, `stryker` and `jb cleanupcode`, short options and `--verbose`/`--quiet`/`--help`
belong to the tool (`--help` passes through unfiltered); dtk honours only `--vv`, `--show-log`, `--tee` and
`--max-lines` there, and the test-only options are a usage error. Filters needing more than the text implement
`IContextualOutputFilter` and get a `FilterContext` (`FilterContext.Unknown` under `dtk pipe`, where they say what they
could not compute). `jb cleanupcode` is an `ISnapshotFilter`: `FileContentSnapshotter` hashes the target's tree before
and after (only the file types `ISnapshotFilter.CanChange` names and, in a git work tree, only files `IGitWorkingTree`
says git does not ignore; skipping `bin`, `obj`, hidden directories, `node_modules`, `artifacts`, `StrykerOutput`;
bounded to 20,000 files and 256 MiB, else `changed files not computed`), because jb rewrites every file it processes.
`GitWorkingTree` starts the `git` it finds in a `PATH` directory, never a bare `git` (Windows would try the working
directory first). The build, test, publish and pack filters read `FilterContext.WorkTreeChanges` (git's changed files:
since the merge base with `origin/HEAD`, plus uncommitted and untracked, spelled from the working directory as given;
unknown, not "uncommitted only", without that merge base) only when the report lists warnings and declared no error
(`MsBuildDiagnosticReport.ChangesFor`): they list those files' warnings, and those naming no file, and count the rest.
A project-level diagnostic (`App.csproj : warning NU1903`) is filed under the file before its level. No changed file,
a changed build configuration file (project, `.props`/`.targets`, `.editorconfig`, `global.json`, …), `dtk pipe` or no
work tree lists every warning, as before. Stryker's survivors
are not on stdout: `StrykerReport` reads `mutation-report.json` through `IArtifactFileReader` (the path Stryker prints,
rejoined from its 80-column wrap, else the newest under `StrykerOutput`, or under `-O <dir>`); without the json
reporter survivors are not listed. A localized `dtk pipe test` is recognised, not parsed: `LocalizedTestOutput` matches
`LocalizedTestSummaryStrings`, generated from the SDK's satellite assemblies by `eng/localization/ExtractTestSummaryStrings.cs`
(`dotnet run eng/localization/ExtractTestSummaryStrings.cs -- <sdk dir>`).

`dtk init codex` writes a shared `AGENTS.md` section, the `.agents/skills/dotnet-token-killer` skill and a
`PreToolUse` hook in `.codex/hooks.json` (`--global`: `$CODEX_HOME` or `~/.codex`, and `~/.agents/skills`). Codex runs
the hook only after the user approves it under `/hooks`, keyed by a hash of the definition, so `dtk hook codex` and its
`timeout` must never change; `dtk doctor` warns until `config.toml` records an approval.

`dtk init opencode` writes the same `AGENTS.md` section and skill plus a generated, stamped `.opencode/plugins/dtk.js`
(`--global`: `$XDG_CONFIG_HOME/opencode` or `~/.config/opencode`). OpenCode has no hook commands: the plugin's
`tool.execute.before` spawns `dtk hook opencode` (no shell) for `bash` commands containing `dotnet` and mutates
`output.args.command` in place. It spawns the absolute path it finds on `PATH`, never a bare `dtk`: on Windows that
would try the project directory first, before OpenCode's permission check. `OpenCodePluginTests` run it under Node;
CI sets `DTK_NODE_REQUIRED=1`.

`dtk init pi` and `dtk init oh-my-pi` write the shared `AGENTS.md` section and skill plus a generated, stamped
`extensions/dtk.js` (`.pi/`, `.omp/`; `--global`: `$PI_CODING_AGENT_DIR` or `~/.pi/agent`, and `~/.omp/agent`, which
oh-my-pi also moves to `$PI_CODING_AGENT_DIR` when `OMP_PROFILE`/`PI_PROFILE` are unset; a leading `~` is expanded).
When both resolve to one directory, `init oh-my-pi --global` writes pi's install, its uninstall removes nothing, and
its global `DescribeHooks` is empty, so doctor and `SharedArtifactsInUse` see only pi. One
body (`PiExtension`) serves both: its `tool_call` handler mutates `event.input.command` (pi runs the args it passed)
*and* returns `{ input }` (oh-my-pi runs a returned input, 18.2.1+), and never throws, since a throw blocks the tool
in both. It shares `PluginRuntime` (PATH lookup, spawn) with the OpenCode plugin, whose bytes a test pins. pi's
project scope needs project trust; init and doctor only say so. `PiExtensionTests` run it under Node.

`dtk init antigravity` writes the shared `AGENTS.md` section and skill plus a `"dtk"` hook group in `.agents/hooks.json`
(`--global`: `~/.gemini/config/hooks.json`, with the section in `~/.gemini/GEMINI.md`). `dtk hook antigravity` replies
`{"decision":"ask","overwrite":{"CommandLine":…}}` — never `allow`, which auto-approves. Hooks run through
`sh -c`/`cmd /c` and a failing hook blocks the command, hence `|| exit 0`. Gate G results are in the PR that added it.

`dtk init cursor` writes `.cursor/rules/dtk.mdc` and a `preToolUse` entry in `.cursor/hooks.json` (`--global`:
`~/.cursor/hooks.json`, hook only). `dtk hook cursor` must always print JSON — Cursor blocks the tool on any output
that does not match its schema — so every non-rewrite is `{}`; a rewrite carries `permission: "allow"`, so it is
gated by `IsAutoApprovable` like Copilot CLI's. doctor probes it one simple command per subcommand. `dtk init devin`
(alias `windsurf`) writes `.devin/rules/dtk.md` and `.devin/hooks.v1.json`, whose root is the hooks object
(`HookRegistrationSpec.ContainerKey: null`); globally `~/.config/devin/config.json` and a section in
`~/.codeium/windsurf/memories/global_rules.md`. Both harnesses also import Claude Code's hooks; a double rewrite is
harmless. Unverified points are listed in docs/articles/harness-verification.md.

`dtk init droid` writes the shared `AGENTS.md` section and skill plus a `PreToolUse` entry for the `Execute` tool,
in the file `FactoryDroidHooks.ResolveTarget` picks (Droid merges `hooks.json` over `settings.json`'s `hooks` per
event key, so dtk writes where `PreToolUse` already lives, not counting a `hooks.json` holding only dtk's own entry,
then removes its entry from the other candidates; uninstall cleans every candidate; doctor's `InspectApproval` warns
when dtk's entry sits anywhere else). `--global` uses
`$FACTORY_HOME_OVERRIDE/.factory` or `~/.factory`. `dtk init crush` writes the section and skill plus a marked section
in `.crushrc` (or an existing `crushrc`), a Bash script Crush runs, so `CrushrcFile` edits only between its markers
and refuses a damaged section; `--global` uses `$CRUSH_GLOBAL_CONFIG`, `$XDG_CONFIG_HOME/crush` or `~/.config/crush`
(`crushrc`, `CRUSH.md`). `dtk hook crush` replies in Crush's own envelope and never with a `decision` (Crush's `allow`
skips its permission prompt). Doctor reads the `crushrc` registration as text (`HookInstallation.IsScriptRegistration`).
`eng/gates/crush-gate.sh` runs the real `crush` against a mock model to prove the rewrite.

`dtk init kilo` writes the shared `AGENTS.md` section and skill plus `.kilo/plugin/dtk.js` (`--global`:
`$KILO_CONFIG_DIR`, `$XDG_CONFIG_HOME/kilo` or `~/.config/kilo`). Kilo Code is an OpenCode fork whose loader accepts
OpenCode's plugin format, so `KiloPlugin.Body` is `OpenCodePlugin.BodyFor("kilo", "Kilo Code")`; `OpenCodePlugin.Body`
itself stays byte for byte (a SHA-256 pin). `dtk init amp` writes the section and skill plus `.amp/plugins/dtk.js`
(`--global`: `$XDG_CONFIG_HOME/amp` or `~/.config/amp`): an `amp.on("tool.call")` handler that returns
`{ action: "modify" }` with the rewritten command in the field that held it, and otherwise `{ action: "allow" }` —
Amp requires a result, and a throw stops its thread. `dtk hook kilo|amp` reply like `dtk hook opencode`.
`eng/gates/kilo-gate.sh` runs the real `kilo` CLI against the mock model.

`dtk init <provider> --uninstall` (respects `--dir`/`--global`) removes what that install writes, through
`UninstallHelpers` (every integrator implements `IUninstallIntegrator`): dtk's hook entries (the install's own match),
marked sections, and generated files only when their stamp or exact content proves them dtk's; edited files are kept.
A shared `AGENTS.md`/`GEMINI.md`/copilot instructions/skill stays while another provider's dtk hook is registered in
the same scope. It never edits rtk's config or Codex's `config.toml`. `UninstallIntegrationTests` round-trips every
provider in both scopes against the whole temp tree.

Ctrl+C (SIGINT) and, on Unix only, SIGTERM cancel the wrapped dotnet command (`RunCancellation`, in
`src/DotnetTokenKiller.Cli/Infrastructure/`): SIGTERM cancels at once; Ctrl+C cancels only after a 5 s grace period,
because the terminal usually delivers it to the child too, which then exits on its own; a second signal of either
kind takes the default action and kills dtk immediately. A captured run's cancellation kill-and-reap is bounded by
its own 5 s grace (`ProcessCommandRunner.ReapGracePeriod`). An attached passthrough (`dotnet run`, `dotnet watch` —
anything `PassthroughRunUseCase.KeepsStdioAttached`) leaves the first Ctrl+C to the child instead of starting the
grace period (`RunCancellation.LeaveInterruptToChild`), since the child owns the terminal and may legitimately take
longer to shut down, or never exit.

`DotnetTestFilterTests`' `dotnet_test_mtp_*` fixtures are real `dotnet test` output, not hand-written: a .NET 10 SDK
run of an MSTest 4.0.2 project (the `dotnet_test_mtp_xunit3_*` ones: an xunit.v3.mtp-v2 4.0.2 project) under
Microsoft.Testing.Platform (`"test": {"runner": "Microsoft.Testing.Platform"}` in `global.json`), with the machine path
replaced by `/test/project/root`. The two shapes differ: MSTest prints the message before the `from <assembly>` line,
xUnit v3 after it.

## Git Hooks

The pre-commit hook auto-formats staged `.cs` files and validates `.csproj`/`.props` files. Install it once with:

```bash
git config core.hooksPath .githooks
```

## Benchmarks

`benchmarks/DotnetTokenKiller.Benchmarks.Corpus` holds the fixture corpus, a seeded log generator
and the savings engine; `benchmarks/DotnetTokenKiller.Benchmarks` holds the BenchmarkDotNet suite.

Performance here has two dimensions, gated differently:

- **Token savings** is deterministic and hard-gated. `SavingsBaselineTests` compares every scenario
  against `benchmarks/DotnetTokenKiller.Benchmarks.Corpus/Baselines/savings-baseline.json` and runs
  as part of `dotnet test`. **Changing a filter's output changes its savings and fails this test.**
  That is intended: regenerate with `update-baseline` and let the diff show how the numbers moved.
- **Timings are never gated.** Shared CI runners vary too much for a threshold to mean anything, so
  the suite runs on demand via the `Benchmarks` workflow and uploads its results as artifacts. See
  [Performance](docs/articles/performance.md) for every dated figure referenced in this section.

Two costs cannot be measured in process and have their own verbs instead of BenchmarkDotNet jobs:

- `cold-start` times the built `dtk` binary end to end in four scenarios, 55 dtk spawns each (the
  wrapped scenarios also spawn the fake child alone 55 times): `dtk pipe build` with a fixture on
  stdin, and `dtk dotnet build` wrapping a generated shell-script `dotnet` on the child's `PATH`
  that either exits at once, sleeps 1000 ms first, or sleeps 1000 ms first and prints a 1024 KB
  generated build log. The wrapped scenarios pair a run of the fake child alone with a run of dtk
  around it on every iteration, alternating which goes first, and report the paired difference as
  dtk's overhead. The instant child is the worst case (background setup can overlap only dtk's own
  work); the sleeping child is the best case (an idle CPU). For output this fixture's size (2.6 KB),
  a real build's cost lies between them; dtk's per-line tee write and flush still run in the pump
  and grow with output size, while token counting now overlaps the child except for the last chunk
  (under 64 K chars) and stderr, so that bracket says nothing about a much larger build log's tee
  cost — the fourth scenario keeps the same idle-CPU sleeping child but swaps in the 1024 KB log,
  isolating the tee-and-final-chunk cost at that size from process-spawn overhead. Every sample must print the build filter's
  summary line, because the real SDK found on `PATH` by mistake also exits 1. The header prints any
  `DOTNET_*`/`COMPlus_*` variables, the binary's `runtimeconfig.json` properties, and a
  `State: <root> (<filesystem>)` line, since all three move the figures: state defaults to the temp
  root (tmpfs on the measuring machine) or, with `--state-dir <dir>`, a caller-chosen directory on a
  real disk. Needs a POSIX shell. See [Performance § Cold start](docs/articles/performance.md#cold-start)
  for measured figures.
- `tokenizer-load` times the one-time tiktoken vocabulary load, **one fresh process per sample**.
  `Microsoft.ML.Tokenizers` caches the parsed vocabulary in internal static state, so an
  in-process benchmark measures a cache hit — microseconds for something that costs about 113 ms.
  Do not "simplify" this back into a `[Benchmark]`; there is no in-process form of it that is not
  a lie. See [Performance § Tokenizer load](docs/articles/performance.md#tokenizer-load) for measured
  figures.

See [Performance](docs/articles/performance.md) for the Native AOT, Static SQLite, Windows x64 packaged shim,
`dtk hook`, and OpenCode plugin cold-start figures.

Both fail loudly — non-zero exit, the child's own output — rather than reporting a fast number they
did not measure. A BenchmarkDotNet run that matches no benchmark also exits non-zero, so a typo in
the workflow's `filter` input cannot go green with an empty artifact.

## Native AOT

The tool ships as RID-specific packages: native AOT for linux-x64, linux-arm64, linux-musl-x64,
linux-musl-arm64 and osx-arm64; win-x64 as a framework-dependent package (`Runner="dotnet"`) whose
packaged shim is that same Native AOT `dtk.exe`; and the framework-dependent `any` package everywhere
else, Windows arm64 included (`ToolPackageRuntimeIdentifiers` in the CLI csproj). win-x64's packaged shim
(`DtkPackagedShim`, target `UseNativeBinaryAsPackagedShim`) is copied by the SDK, by file name and unchecked,
to `~/.dotnet/tools/dtk.exe`, so every shell runs the native binary while `dotnet tool run`, tool manifests
and `dnx` run `dtk.dll` on the runtime; that exe uses `SQLitePCLRaw.bundle_winsqlite3` (`DtkUseWinSqlite3`)
because nothing ships beside it. `eng/aot/pack-windows.sh` verifies the packed shim byte for byte and writes
native symbols to `artifacts/aot/win-x64-symbols/dtk.pdb`; `eng/aot/test-windows.sh` checks the install. A
packaged shim is needed at all because the SDK writes a `dtk.cmd` batch file for a plain native tool: Git Bash,
Claude Code's shell on Windows, cannot run it, and cmd re-parses `| & ^ %` in arguments from pwsh and Git Bash
(docs/superpowers/specs/2026-09-13-linux-windows-aot-design.md). The musl RIDs must stay listed: the SDK's RID
graph maps them to the glibc RIDs, so Alpine would otherwise install a binary that cannot run there.

CI's `aot-package.yml` packs each Linux RID in Microsoft's cross-build image against its sysroot
(`eng/aot/pack-linux.sh`: glibc 2.27, the floor .NET supports, or musl 1.2.3) and osx-arm64 on macOS, then
installs and tests every package on a runner of its own architecture (`eng/aot/test-package.sh`, inside
`mcr.microsoft.com/dotnet/sdk:10.0-alpine` for musl). The glibc packages must also pass
`eng/aot/check-glibc-floor.sh` (no symbol above GLIBC_2.27) and `eng/aot/smoke-old-glibc.sh` (start, filter
and track on Rocky Linux 8). `fallback-package.yml` tests `any` on Linux and on Windows, where it also runs the
integration suite and a smoke test from Git Bash, pwsh and cmd. `publish.yml` pushes the RID packages before
the pointer. The RID list and its runners live only in `aot-rids.yml`, which `ci.yml` and `publish.yml` both
call; add or change a RID there. The Windows shell smoke test is the local action
`.github/actions/smoke-windows-shells`, shared by both package workflows. A local Release build of the CLI
carries the AOT feature switches in its runtimeconfig (`PublishAot=true` in the csproj), so `cold-start` on
`bin/Release` measures an AOT-like JIT build, not the shipped fallback; measure the installed `any` package for
fallback figures.

linux-x64 and linux-arm64 link SQLite statically (`DtkLinkSqliteStatically` in the CLI csproj), because
SQLitePCLRaw's `libe_sqlite3.so` needs GLIBC_2.34 (ericsink/SQLitePCL.raw#674). glibc 2.27 has no `fcntl64`,
so the `CompileFcntl64Shim` target compiles `Native/fcntl64.c` and passes the object as a `LinkerArg`. Do not
turn it into a `NativeLibrary` item (it is added after the ILC targets copy those into the link, which then
fails with "undefined symbol: fcntl64") or a `-Wl,--defsym` alias (lld rejects it). `LinkNative` does not list
the shim object as an input, so after editing only `Native/fcntl64.c` delete `obj/` before publishing again.
`-p:DtkLinkSqliteStatically=false` packs a dynamic build for comparisons. A local publish without `-p:SysRoot`
compiles the shim with the host's C compiler (clang, or gcc through the ILC fallback) and needs the host's
glibc; only `pack-linux.sh` packs carry the 2.27 floor. The `any` package
records runs on glibc < 2.34 but cannot read them there (`gain`, `reset`, retention). With SQLite linked in,
`LD_DEBUG=files` no longer shows whether a tracked run or tracking off loads SQLite; `SqliteLoaderTests`
checks that on macOS with `DYLD_PRINT_LIBRARIES`.

Spectre.Console.Cli does not support Native AOT. dtk keeps it under a contained exception
(docs/superpowers/specs/2026-09-13-native-aot-design.md): both `dtk` and `Spectre.Console.Cli` are
rooted, the only two trim/AOT suppressions are on `SpectreCommandApp.Create` (IL3050) and
`TypeRegistrar.Register` (IL2067), and the native compile's IL2104/IL3053/IL3000 from Spectre stay
warnings. Do not remove those suppressions by making `Register` a no-op: that breaks Spectre's
built-in `dtk cli …` commands (`SpectreBuiltInCommandTests`). Do not give a settings class a
dictionary, value-type array, nullable or converter option without first extending `AotParityTests`:
`CommandSettingsAotGuardTests` fails until you do.

`DTK_TEST_BINARY` runs the CLI integration suite against any dtk binary; `DTK_AOT_BINARY` enables the
parity tests; `DTK_AOT_PACK_LOG` checks a pack log's warnings. CI also sets `DTK_AOT_REQUIRED=1`, which
makes those tests fail instead of skip when either variable is missing. `IsAotCompatible` is on for the three
libraries, so a trim- or AOT-unsafe call fails the normal build.

## Tracking

A tracked run writes one JSON file to `<database file>.pending/` beside the tracking database (by default
`tracking.db.pending/`) and opens no SQLite connection. Readers (`gain`, with `--coverage` and `--export`;
`reset`; retention) fold the journal first under `<database file>.pending/.lock`, claiming files into
`folding-<id>/` and recording the id in the `folds` table, so a fold interrupted at any point is neither lost
nor duplicated. A warm-up folds in the background when 64 or more files wait. `SqliteLoaderTests` uses `gain`
as its positive control for that reason. `:memory:` data sources insert directly.

A tracked run also records a read baseline (`baseline_tokens`, `ReadBaseline`): the tokens of the last N raw lines
under `--max-lines N`, at most `ReaderLimitTokens` (8,000), else `min(raw, 8000)`. `gain` reports a `NULL`
`baseline_tokens` as `min(input, 8000)` and counts the run as estimated. An older dtk folding the shared journal drops
the field.

## Tee Logging

A truncated tee log's sole signal is its body's last line, `[dtk: output truncated at <N> bytes]`
(`TeeTruncationMarker.IsMarkerLine`), matched by exact shape regardless of the cap value. There is no header field
for it: `TeeLogHeader.TryReadFields` rejects any key it does not recognise, so adding one would make a truncated log
unreadable by an older dtk sharing the same tee directory, while a body line has no such compatibility hazard — an
older dtk simply displays it like any other line. Rendering (`TeeTruncationMarker.Render`) and detection are shared
between the writer (`FileTeeSession`) and reader (`TeeLogRenderer`) so the two can never disagree about whether a
log was truncated.

## Architecture & Stack

- **Target framework**: net10.0
- **CLI framework**: Spectre.Console + Spectre.Console.Cli
- **Testing**: xunit + FluentAssertions + Spectre.Console.Testing
- **Package management**: Central via `Directory.Packages.props` — all version numbers go there, `.csproj` files omit
  versions. The one exception is `samples/SampleApp.BadPackage`, whose deliberately nonexistent
  `DotnetTokenKiller.DoesNotExist` reference (it triggers NU1101 for the restore tests) carries a `VersionOverride`
  so that no fake pin sits in `Directory.Packages.props`

## Code Style

Enforced via `.editorconfig` and build-time analyzers (Roslynator, SonarAnalyzer, Microsoft.CodeAnalysis.NetAnalyzers):

- `TreatWarningsAsErrors` is enabled — all analyzer warnings must be resolved
- `.editorconfig`'s "SonarQube parity" block raises to `warning` the Sonar way rules SonarAnalyzer.CSharp ships
  disabled (S107, S110, S1192, S1479, S2342, S2436, S3776, S6664, S6669) and the Info-level VSTHRD202, so the build
  fails on those before the SonarQube run does. Any other Info-level diagnostic still passes the build although
  SonarQube imports it. They stay off in tests (except VSTHRD202) and `benchmarks/`, where the SonarQube run raises
  none of them
- File-scoped namespaces (`namespace Foo;`)
- `var` preferred throughout
- Private fields: `_camelCase`; async methods must end in `Async`
- Interfaces: `IPascalCase`; type parameters: `TPascalCase`
- Line endings: LF only; no trailing whitespace; no BOM; 4-space indent for `.cs`, 2-space for XML/JSON/YAML
- Every number a filter prints uses `CultureInfo.InvariantCulture` (a French locale must not turn `0.34s` into
  `0,34s`). Durations go through `DurationFormat.Format(ms, exact)`: pass `exact` only when the source gave the figure
  below the second (milliseconds, a decimal point, `Time Elapsed 00:00:02.34`); VSTest's whole-unit `Duration: 1 s`
  is not, and renders as `1s`, never `1.00s`. A total over several sources is exact only if every part was.
