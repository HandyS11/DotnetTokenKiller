# Usage Guide

Every command dtk supports, the flags it accepts, and what each one changes about the output. If you only need the short version: prefix any supported `dotnet` command with `dtk` and everything else stays the same.

## General Syntax

```sh
dtk [OPTIONS] <COMMAND>
```

### Global Options

| Option | Description |
|--------|-------------|
| `-h`, `--help` | Print help information |
| `-v`, `--version` | Print version information |

## Commands

The `dotnet` word is optional for the filtered subcommands: `dtk test --filter "Category=Unit"` runs `dtk dotnet test --filter "Category=Unit"`, and `dtk build`, `dtk restore`, `dtk clean`, `dtk format`, `dtk list package`, `dtk publish`, `dtk pack`, `dtk tool restore`, `dtk ef migrations`, `dtk ef database`, `dtk stryker` and `dtk jb cleanupcode` work the same way. They are not listed in `dtk --help` or in shell completion.

### `dtk dotnet build`

Run `dotnet build` with filtered output. All positional arguments and flags are forwarded:

```sh
dtk dotnet build
dtk dotnet build --configuration Release
dtk dotnet build src/MyProject/MyProject.csproj
dtk dotnet build --no-restore
dtk dotnet build -q                  # quiet: filtered content only, no DTK meta-output
```

On success, output is reduced to a single summary line, `✓ dotnet build: 0 errors, 0 warnings (15 projects, 16.26s)`
when MSBuild's own summary declared both counts. The count is what this build reported: MSBuild repeats no warning of
a project that is up to date, so `--no-incremental` gives a full count. On failure, errors are grouped by file with workspace-relative paths, each as `(line,col) CODE: message`; a build that only warns lists its warnings the same way. A file's diagnostics that share a code and a message read once, with each position, in line order, and a count (`(96,59) (99,59) (111,59) CS1503 ×3: message`; a line lists at most 20 positions and then counts the rest, `… +N more`, with the count and the file's heading keeping the full numbers), and a file that comes to a single line is printed on it, led by its name (`src/Foo.cs(8,10) CS1002: ; expected`), with no heading. Messages are printed whole, up to 400 characters for an error and 160 for a warning; links are removed with the "see …" that introduced them, and the `System.` and `Microsoft.` namespaces inside a quoted type name are dropped (`'System.Collections.Generic.IEnumerable<int>'` reads `'IEnumerable<int>'`; a quoted package, assembly, path or file name is left as written). A `Top codes:` line, ranking the codes among the diagnostics listed, follows only when the build reported more diagnostics than are listed (a project built for several target frameworks reports each diagnostic once per framework, and dtk shows it once) and more than one code is listed. The status line then says `6 warnings (3 distinct)` when the repeats account for the difference, and `4 warnings (3 shown)` when some of what MSBuild counted matched no pattern. The summary counts the projects involved, those that failed as well as those that built, by project file (a solution is not a project), and a multi-targeted project counts once.

In a git work tree, a build without errors lists only the warnings of the files the work in progress changed, since
those are the ones the change may have caused, and counts the others on one line with their most frequent codes:

```text
src/App/OrderService.cs(42,13) CS0219: The variable 'total' is assigned but its value is never used
164 warnings in unchanged files not shown (dtk log build --filtered): CA1822 (50x), CS8618 (30x), IDE0005 (12x), …
✓ dotnet build: 0 errors, 336 warnings (165 distinct), 1 in changed files (14 projects, 45.20s)
```

A changed file is one that differs from where the current branch left the default branch (`origin/HEAD`), committed
or not, or an untracked file git does not ignore. The status line ends `, none in changed files` when none of them has
a warning. A project-level warning, which MSBuild prints without a position (`App.csproj : warning NU1903: …`), is
filed under its project file; a warning that names no file at all (`CSC : warning CS8032: …`) is listed too, since
nothing says the change did not cause it. When some of the warnings MSBuild counted matched no pattern, the count says
how many were read, `6 warnings (4 parsed)`, since they cannot be placed in a changed file or out of one.

Every warning is listed as before when the work in progress changed the build's configuration, which can raise a
warning in any file: a project file, a `.props` or `.targets` file (`Directory.Build.props`,
`Directory.Packages.props`), `.editorconfig`, a `.globalconfig` or `.ruleset`, `global.json`, `nuget.config` or
`Directory.Build.rsp`. So it is with no changed file at all (a fresh clone, a CI checkout), without an `origin/HEAD`
(a clone has one; a remote added with `git remote add` has none until `git remote set-head origin --auto`), outside a
git work tree, when git cannot be run, or when the build declared an error. `dtk log build --filtered`
lists them all, grouped, at any time, from the log of the last build. `dtk dotnet publish` and `dtk dotnet pack` do the same.
The summary is always the last line (`✓ dotnet build …`, or `✗ dotnet build failed (exit 1): 3 errors, 1 warning …`
when the exit code is non-zero), so `| tail -1` carries the verdict. A coding agent should read the whole (short) output instead of piping it into `tail` or `grep`, which would drop the diagnostics above the status line or the status line itself.

### `dtk dotnet test`

Run `dotnet test` with filtered output:

```sh
dtk dotnet test
dtk dotnet test --filter "Category=Unit"
dtk dotnet test --configuration Release
dtk dotnet test src/MyProject.Tests/MyProject.Tests.csproj
dtk dotnet test -q                   # quiet mode
```

Passing tests are summarized with counts. When the run compiled with warnings, the status line ends with their count and up to three top codes (`· 3 build warnings (CS0219×2, CS8602)`); a build that is already up to date prints none, so the count covers only the projects this run compiled and moves from one run to the next (MSBuild prints `->` lines for up-to-date projects too, but repeats none of their warnings, so the zero says the same). When the output shows MSBuild built projects (its `X -> ….dll` lines) and the build raised no warning, the status line says so: `· 0 build warnings`. A `--no-build` run prints no such lines and adds nothing, nor does a failing run, a `--list-tests` listing or a run in which no test matched. In a git work tree the warnings of the files the work in progress changed (as for `dtk dotnet build`) are listed above the report, and the status line says how many there are (`· 3 build warnings (CS0219×2, CS8602), 1 in changed files`, or `, none in changed files`): that, not the count, says whether a change added one. Failing tests show the test name, duration, error message, and a clean stack trace with relative paths. Failures that share a message and a location are listed once, as `5 failed the same way: A.T1, A.T2, A.T3, A.T4, A.T5` (a test that failed twice is named once, `A.T1 ×2`), with that message and location; the group names every test while the run has at most 15 failures, and above that the first three and `+N more`; under `--show-output` they must also share their output. The groups of two or more come first, the largest first, then the other failures in order. The 15-entry limit counts these entries, a group being one, and `+N more failures` counts the tests none of the entries shown covers. A failure without a location (an assembly built without PDBs) is never grouped, whatever its message. The status line of a failing run opens with `✗` (`✗ dotnet test: 1 failed, 3 passed (1 project, 0.07s)`). The messages of the entries shown (at most 15; a group is one entry) share 4,500 characters: a single entry keeps up to 3,000, enough for an aggregated assertion or a container's validation errors, and none gets fewer than 300; a nested exception's innermost cause keeps two thirds of its message's share. xUnit/NUnit/MSTest adapter banners, license warnings, and framework internals are stripped.

Three options belong to `dtk dotnet test` (and `dtk pipe test`) alone; see [Test options](#test-options) for `--names`, `--show-output` and `--fail-on-empty`. `--list-tests` prints the test names as before.

### `dtk dotnet restore`

Run `dotnet restore` with filtered output:

```sh
dtk dotnet restore
dtk dotnet restore src/MyProject/MyProject.csproj
dtk dotnet restore -q
```

Restore errors include the error code, message, and workspace-relative project path, one line each, followed by the
status line `✗ dotnet restore: 2 errors`.

### `dtk dotnet clean`

Run `dotnet clean` with filtered output:

```sh
dtk dotnet clean
dtk dotnet clean --configuration Release
dtk dotnet clean -q
```

A successful clean prints `✓ dotnet clean`. A failed one lists its first five error lines, then `... and N more errors`
when there are more, and ends with the status line `✗ dotnet clean: 7 errors`, which counts every error.

### `dtk dotnet format`

Run `dotnet format` with filtered output:

```sh
dtk dotnet format
dtk dotnet format MyApp.slnx
dtk dotnet format --verify-no-changes
dtk dotnet format -q
```

When nothing needs formatting, the raw command produces no output at all. dtk synthesises a `✓ dotnet format (nothing to format)` confirmation so AI agents receive an explicit positive signal. When `--verify-no-changes` finds violations, they are grouped by file and code, one line each, with workspace-relative paths, and the last line is the verdict:

```text
Fmt/F.cs: WHITESPACE ×10 (5:28 insert 1 space, 7:17 insert 1 space, 7:18 insert 1 space, 11:9 delete 2 chars, 11:28 insert 1 space, 11:29 insert 1 space, 11:31 insert 1 space, 11:33 insert 1 space, 11:34 insert 1 space, 12:18 delete 1 char)
Fmt/A.cs: WHITESPACE ×5 (2:1 insert newline, 2:15 newline, 3:21 newline + 4 spaces, 9:7 insert 2 spaces, 11:1 4 spaces)
Fmt/B.cs: WHITESPACE ×2 (8:25 newline + 8 spaces, 10:40 newline + 12 spaces)
Fmt/B.cs: IDE0005 (1:1): Using directive is unnecessary.
Fmt/B.cs: IDE0161 (3:11): Convert to file-scoped namespace
Fmt/B.cs: IMPORTS (1:1): Fix imports ordering.
Fmt/NoFinal.cs: FINALNEWLINE (6:2 insert newline)
✗ dotnet format: 21 violations in 4 files
```

Each position is `line:col`, in line and column order, and `×n` appears only for a group of more than one. A whitespace violation says what to change there: the text the tool puts in (`newline + 4 spaces`, `4 spaces`), or `insert …` and `delete n chars`. A violation with no change to name (`IMPORTS`, `CHARSET`, an analyzer's diagnostic) has its message once, after the positions; the same code with different messages in one file keeps a line for each message. The `[project.csproj]` suffix is dropped, and a diagnostic the tool reports twice counts once. The files with the most violations come first, ties in name order. A line lists at most 20 positions, then ` … +N more` (`×n` keeps the full count), and the report at most 40 lines, then one line such as `… 6 more groups in 2 files (dtk log)`; the verdict counts everything either way. It reads `⚠` instead of `✗` when the exit code is zero.

### `dtk dotnet list package`

Run `dotnet list package` with filtered output, covering all four of its variants:

```sh
dtk dotnet list package
dtk dotnet list package --outdated
dtk dotnet list package --deprecated
dtk dotnet list package --vulnerable
```

The plain variant collapses packages shared by every project into one `all projects:` line, then
lists only each project's remaining additions. The `--outdated`, `--deprecated`, and `--vulnerable`
variants group findings by package across projects instead of repeating them per project, and a
clean audit run (no findings) collapses to a single `✓` line. Output is capped at 30 package groups,
with an explicit truncation line if there are more. The summary is always the last line:
`✓ dotnet list package (8 projects, 21 packages)` for the plain variant and
`⚠ dotnet list package --outdated: 1 package with updates (all 8 projects)` when an audit variant finds something
(`✗` instead on the rare non-zero exit).

If the output arrives in a shape dtk does not recognise — a localised SDK or a future column layout — dtk
prints it unfiltered, followed by the
`⚠ dotnet list package: unrecognized output, passed through unfiltered` line, rather than guessing.
`dotnet list package --format json` is machine-readable, so dtk passes it through untouched and without that line.
`dotnet list package` always exits 0, even when it reports vulnerable packages, so this is the only
signal available: a clean `✓` from dtk always means dtk read the tables, never that it failed to.

#### Which spellings are filtered

dotnet takes the project or solution of `list package` between the two words, and rejects it after them. dtk filters
both spellings, and hands dotnet the target between the words either way:

```sh
dtk dotnet list package                 # filtered
dtk dotnet list package --outdated      # filtered
dtk dotnet list MyApp.sln package       # filtered (dotnet's own spelling)
dtk dotnet list package MyApp.sln       # filtered (runs dotnet list MyApp.sln package)
```

The target must be one word that is not an option; a quoted path with a blank in it is fine on the command line, but
the generated agent hooks leave such a command as written. The noun-first spelling .NET 10 added is not matched yet,
and passes through to `dotnet` **unfiltered**, recorded under `package` in `dtk gain --coverage`:

```sh
dtk dotnet package list                 # NOT filtered — noun-first spelling
```

### `dtk dotnet publish`

Run `dotnet publish` with filtered output:

```sh
dtk dotnet publish
dtk dotnet publish src/MyApp/MyApp.csproj -c Release
dtk dotnet publish -r linux-x64 --self-contained
```

Diagnostics are summarised exactly as for `dtk dotnet build`. On success each project's publish directory, with a
workspace-relative path, sits directly above the summary line, which stays last. The `0 errors, 0 warnings` counts appear only when the output carries MSBuild's summary, which `dotnet build` prints and publish and pack print only with `-clp:Summary`:

```text
  MyApp -> src/MyApp/bin/Release/net10.0/publish/
✓ dotnet publish (2 projects)
```

On failure the output is the build's error layout ending in the `✗` summary line, and no publish directory is listed.

### `dtk dotnet pack`

Run `dotnet pack` with filtered output:

```sh
dtk dotnet pack
dtk dotnet pack -o artifacts
dtk dotnet pack -c Release -p:Version=1.2.3
```

Diagnostics, including NuGet's `NU5xxx` pack warnings, are summarised exactly as for `dtk dotnet build`. On
success every package created (`.nupkg` and `.snupkg`), with a workspace-relative path, sits directly above the
summary line, which stays last:

```text
  artifacts/MyLib.1.2.3.nupkg
  artifacts/MyLib.1.2.3.snupkg
✓ dotnet pack (1 project)
```

On failure the output is the build's error layout ending in the `✗` summary line, and no package is listed.

`dtk dotnet publish --interactive` and `dtk dotnet pack --interactive` are not filtered: they run with the
terminal attached, as they did before dtk filtered these commands, so a credential provider can prompt for a
private feed. They are recorded as unmeasured passthrough runs.

Output that another program reads is not filtered either: `dtk dotnet list package --format json`, and `-getProperty`,
`-getItem` or `-getTargetResult` (also spelled `--getProperty` or `/getProperty`) on `build`, `test`, `restore`,
`clean`, `publish` and `pack`, print exactly what `dotnet` prints, so `| jq` and command substitution keep working.
dtk's own options (`-q`, `-v` without a level, `--show-log`) are dropped from these runs, which are recorded like the
`--interactive` ones.

Two of dtk's options cannot be honoured on a run that is passed through like these, or under [`DTK_RAW=1`](#raw-output):
`--tee`, which promises a file, and `--fail-on-empty`, which changes the verdict. Rather than run without them, dtk
prints one line and exits with code 1 before `dotnet` starts:

```text
dtk: --tee needs a filtered run, but the output is machine-readable
```

The display options `--max-lines`, `--names` and `--show-output` are dropped instead, with one warning each on stderr
(`dtk: --max-lines ignored: --interactive is set`), and the run goes ahead.

### `dtk dotnet tool restore`

Run `dotnet tool restore` with filtered output:

```sh
dtk dotnet tool restore
```

On success one line names the commands the restored tools provide
(`✓ dotnet tool restore: 2 tools (dotnet-ef, jb)`). On failure each distinct error line is kept once, with paths
shortened, and the status line counts the errors, plus the tools restored when there were any
(`✗ dotnet tool restore failed (exit 1): 1 error`, `… 2 errors · 3 tools restored`); the output never says how many
tools a failed restore attempted, so neither does dtk. dtk's options work as they do on the other dotnet verbs. Like
`publish` and `pack`, `dtk dotnet tool restore --interactive` is not filtered, so a credential provider can prompt for
a private feed. The other `dotnet tool` commands (`run`, `install`, `list`, …) pass through unchanged.

### `dtk dotnet ef migrations` and `dtk dotnet ef database`

Run the Entity Framework Core tool's `migrations` and `database` commands with filtered output:

```sh
dtk dotnet ef migrations add Initial
dtk dotnet ef database update
```

The `Build started...` and `Build succeeded.` lines are dropped, and so are the application's own `info`, `dbug` and `trce` log blocks, replaced by one `(N log messages hidden — dtk log)` line; `warn`, `fail` and `crit` blocks stay. With ef's own `--verbose` only the build lines are dropped. Every result line stays (`Done.`, `Applying migration '…'.`, the migration list, error and exception messages), above a status line: `✓ dotnet ef migrations add: done`, `✓ dotnet ef migrations list: 3 migrations`. ef never prints the compile errors of a failed build, so the status line says where to get them: `✗ dotnet ef migrations add failed (exit 1): build failed — run dtk dotnet build <project> to see the errors` (with the `--project`/`-p` value when one was given). dtk does not build for you.

Three kinds of `ef` run are not filtered, and keep the terminal attached: `dtk dotnet ef database drop` without
`-f`/`--force`, which asks for confirmation; any `ef` command with `--json`, which prints a document; and
`dtk dotnet ef migrations script` without `-o`/`--output`, which prints the SQL itself. Arguments after `--` are the
application's, so they count for none of these. The other `ef` commands (`dbcontext`, …) pass through unchanged.

### `dtk dotnet stryker` and `dtk dotnet jb cleanupcode`

Run Stryker.NET's mutation testing and the ReSharper command-line tools' code cleanup with filtered output:

```sh
dtk dotnet stryker
dtk dotnet jb cleanupcode MyApp.slnx
```

Both commands print nothing useful until they end, so dtk waits and prints the result in one piece, as it does for `build` and `test`.

**Stryker** is reduced to the mutation score, the counts and the survivors, with the banner, `INF` lines, hints and the 80-column report-path wrap removed (`WRN` and `ERR` lines stay, once each):

```text
Survived (3):
  Calc/Calculator.cs: (6,45) Equality → a >= 0 · (8,58) Equality → v <= lo · (8,81) Equality → v >= hi
No coverage: 7 (Calc/Calculator.cs ×7)
✓ dotnet stryker: mutation score 37.50% · 6 killed, 3 survived, 0 timeout, 7 no coverage (12.36s) · report StrykerOutput/2026-11-04.19-31-59/reports/mutation-report.html
```

Stryker prints the survivors to no stream; dtk reads them from the json report, at the path Stryker names (`Your json report has been generated at:`), else the newest `mutation-report.json` under `StrykerOutput` written after the run started. With `-O`/`--output <dir>` the report is searched under `<dir>`. Without the json reporter the survivors are not listed, and dtk says so (`survivors: enable the json reporter to list them here`). At most 20 survivors are listed, grouped by file, then `… N more (report)`. A score below `--break-at` ends `✗ dotnet stryker: mutation score 37.50% below break threshold 90% (exit 2) …`; a failed initial build shows the build's diagnostics grouped as `dtk dotnet build` groups them, then `✗ dotnet stryker failed (exit 1): initial build failed · 1 error`.

**`jb cleanupcode`** prints every file it processed, changed or not, and rewrites them all, so neither its output nor file times say what changed. dtk hashes the files under the target's directory (the solution or project argument's directory, else the working directory) before the run and again after it, and lists the files whose content changed. It hashes only the file types code cleanup can rewrite (C#, Visual Basic, XAML, Razor and Web Forms, HTML, JavaScript and TypeScript, CSS, JSON, XML and project files, C++, T4 and protobuf), and, in a git work tree, only files git does not ignore; it skips `bin`, `obj`, hidden directories, `node_modules`, `artifacts` and `StrykerOutput`:

```text
src/DotnetTokenKiller.Domain/DotnetSubcommands.cs
src/DotnetTokenKiller.Infrastructure/Tracking/TrackerFactory.cs
✓ dotnet jb cleanupcode: 2 files changed (356 processed, 314 skipped)
```

At most 30 files are listed, then `… N more (git status)`; no change reads `✓ dotnet jb cleanupcode: no changes (356 processed, 314 skipped)`. More than 20,000 such files or 256 MiB of them are not snapshotted, and the status line says `changed files not computed (tree too large)`. Under `dtk pipe` there is no before-state: only the counts are printed, with `changed files unknown (piped)`. The counts come from the file list jb prints at its default verbosity; with `--verbosity=ERROR` it prints none, and the status line leaves them out (`✓ dotnet jb cleanupcode: 1 file changed`). A failure (exit 1, 3 or 4) keeps the `Warning:` and `[MsBuild]` lines, jb's `Unable to find target solution file` line, and any line after the `Cleaning up using profile` header that is not a processed file, and ends `✗ dotnet jb cleanupcode failed (exit 4): 1 project load error`. A failure with none of those (jb not restored, say) shows the raw tail of the output above the `✗ … failed (exit 1)` status line.

### Options the tool owns

On `dtk dotnet ef migrations`, `dtk dotnet ef database`, `dtk dotnet stryker` and `dtk dotnet jb cleanupcode`, every
short option and `--verbose`, `--quiet` and `--help` belong to the tool, not to dtk: ef's `-v` is its verbose flag,
Stryker's `-v <version>` names the dashboard version, and jb's `-v` prints its version. dtk honours only its long,
dtk-only options there: `--vv`, `--show-log`, `--tee` and `--max-lines`. `-h`, `--help` or `-?` prints the tool's own
help, unfiltered (`dtk dotnet stryker --help`). The test options `--names`, `--show-output` and `--fail-on-empty` stay
dtk's, so they never reach the tool: as on any subcommand but `dotnet test`, they stop the run before it starts
(`dtk: --names applies only to dotnet test`).

### `dtk pipe`

Filter output on stdin from a command dtk did not run — CI logs, or any invocation the hook
missed:

```sh
# Accurate verdict: the producing command's exit code is passed explicitly.
dotnet build > build.log 2>&1; dtk pipe build --exit-code $? < build.log

# Convenient form. Bash cannot give a pipeline's right-hand side its predecessor's
# status, so without --exit-code a clean log reads as success.
dotnet build 2>&1 | dtk pipe build

dotnet list package --outdated 2>&1 | dtk pipe list package
```

Wrapped runs force English output, but piped text cannot. When `dtk pipe test` recognises nothing and finds a test summary line in another language (any the .NET SDK ships), it keeps the raw tail and names the cause and the remedy instead of the generic "not recognized" line: `⚠ dotnet test: output is localized (fr) — run it through dtk dotnet test, or set DOTNET_CLI_UI_LANGUAGE=en`. The glyph follows `--exit-code`: dtk does not guess a verdict from text it cannot read.

`dtk pipe` takes the same `-q`, `-v` and `--show-log` options as `dtk dotnet` and exits with whatever
`--exit-code` it was given, so a CI step wrapping a failed build still fails. `dtk pipe test` also accepts the [test options](#test-options), and `--tee` and `--max-lines` work as they do on a wrapped run; `dtk pipe build --names` is a usage error. Piped text cannot be changed, so `--names` and `--show-output` use whatever it contains. Piped runs are tracked separately from runs dtk executed itself under a `Source`
column in `dtk gain --coverage`.

Without `--exit-code`, `dtk pipe test` does not print `✓` over a log whose summary declares failed tests, or that shows failed tests or MSBuild's compile errors with their `[project]` suffix; it lists them and ends with `⚠ dotnet test: 12 failed, 9 passed (…)`. A log whose own verdict is not a pass (`Test run summary: Failed!`, `Test Run Failed.`, an aborted run) and that lists no failed test is shown as its tail under `⚠`. A terminal-logger log prints its errors without that suffix, and they are not recognised. `dtk pipe` still exits 0 then; `--exit-code $?` is what gives an exact verdict, `✗` and a failing status. A summary that declares failed tests overrules `--exit-code 0` too. Under [`--fail-on-empty`](#--fail-on-empty), a log in which a project did not build and no test ran exits 8: its build errors stay listed, above `✗ dotnet test: 1 project did not build (34 errors) — --fail-on-empty could not confirm a test ran (exit 8)`.

### `dtk init`

Install dtk integration artifacts for an AI assistant provider:

```sh
dtk init claude      # Claude Code skill + PreToolUse, SessionStart and SubagentStart hooks
dtk init copilot     # GitHub Copilot instructions section
dtk init copilot-cli # GitHub Copilot CLI hook + instructions section
dtk init gemini      # Gemini CLI hook + settings merge
dtk init codex       # Codex CLI hook + AGENTS.md section + skill
dtk init opencode    # OpenCode plugin + AGENTS.md section + skill
dtk init antigravity # Antigravity CLI hook + AGENTS.md section + skill
dtk init pi          # pi extension + AGENTS.md section + skill
dtk init oh-my-pi    # oh-my-pi extension + AGENTS.md section + skill
dtk init cursor      # Cursor rule + rewrite hook (--global: hook only)
dtk init devin       # Devin (formerly Windsurf) rule + rewrite hook; 'windsurf' is an alias
dtk init droid       # Factory Droid rewrite hook + AGENTS.md section + skill
dtk init crush       # Crush rewrite hook (crushrc section) + AGENTS.md section + skill
dtk init kilo        # Kilo Code rewrite plugin + AGENTS.md section + skill
dtk init amp         # Amp rewrite plugin + AGENTS.md section + skill
dtk init aider       # Aider instructions + .aider.conf.yml section
dtk init jetbrains   # JetBrains AI guidelines section
```

All commands accept `--force`/`-f` to overwrite existing files and `--dir <path>`/`-d` to target a specific directory. `--global`/`-g` installs into your home config instead of the project — supported for **claude**, **gemini**, **codex**, **opencode**, **antigravity**, **pi**, **oh-my-pi**, **aider**, **copilot-cli**, **cursor**, **devin**, **droid**, **crush**, **kilo**, and **amp** (the providers with a home config) — and cannot be combined with `--dir`:

```sh
dtk init claude --global      # ~/.claude, applies to every project
```

`dtk integrate` is an alias of `dtk init`.

See [AI Agent Setup](ai-agent-setup.md) for details on what each provider installs.

### `dtk gain`

Display token savings analytics. See [Token Analytics](token-analytics.md) for details.

```sh
dtk gain                       # last 30 days
dtk gain --days 7              # last 7 days
dtk gain --project             # current project only
dtk gain --command build       # filter to a specific command
dtk gain --json                # machine-readable JSON output
dtk gain --export csv          # export raw records as CSV
```

### `dtk log`

Retrieve a previous run's full output instead of re-running it:

```sh
dtk log                  # newest log for this project: last 100 lines
dtk log build            # newest build log for this project
dtk log --list           # what is available
dtk log --index 3        # the 3rd newest
dtk log --lines 300      # a wider window
dtk log --full           # everything
dtk log --all            # include other projects
dtk log test --filtered  # the saved run, filtered again with its own exit code
```

`--filtered` prints the selected log through the filter of the command it recorded, as that run would have printed it without a cap, and writes no new log. It reads the exit code and the arguments the log's header saved, so the verdict is the saved run's, and it lists every warning of a build, publish or pack, not only those of changed files. It takes `--index` and `--all`, and three of the run's options: `--max-lines`, and `--names` and `--show-output` for a test log; `--list`, `--full` and `--lines` are errors with it, and so are those three options without it. A log with no header or no exit code, or whose command has no filter, is refused. A log cut at `tee.maxFileSizeBytes` is filtered as far as it goes, with a `⚠ log truncated at its byte cap` line after the filtered body, right before the status line. `dtk log` exits 0 with `--filtered`; the verdict is in the status line. A log that `dtk pipe` wrote with exit code 0 is re-read as one with no exit code given, since a pipe run without `--exit-code` also records 0: its verdict can then differ from the pipe run's when that run was given `--exit-code 0`.

The footer of a capped run names this command, with the run's `--names` and `--show-output` when it had them: `… 7 more lines (dtk log test --filtered)`, `… 3 more lines (dtk log test --filtered --names)`. Under `dtk log … --filtered --max-lines`, the footer reads `(rerun without --max-lines)`: the same command without the cap prints what was cut.

Logs are written by the tee feature, which defaults to `tee.mode = Failures`: the latest run of each kind (build, test, …) in each project is always saved, so `dtk log` never shows an older run as the latest, and older runs are kept only when they failed with at least 500 bytes of output. Use `dtk config set tee.mode Always` to keep older passing runs too. Logs written by dtk 0.6.0 or earlier carry no project metadata and appear only under `--all`.

A run that dtk did not finish — because dtk itself was killed outright, or you pressed Ctrl-C twice — still leaves a log. `dtk log` shows it with `incomplete` in place of an exit code and a note saying the output ends where dtk was killed. A single Ctrl-C (or SIGTERM on Linux and macOS) lets dtk finish the log; see [Interrupting a run](#interrupting-a-run).

A log that hit `tee.maxFileSizeBytes` stops growing but stays readable: the body ends with a `[dtk: output truncated at <N> bytes]` marker, and `dtk log` shows a note that the output was truncated.

Passthrough subcommands dtk measures but does not filter — `msbuild`, `ef migrations`, and similar — are tee'd like any other run. Interactive passthrough (`run`, `watch`) stays attached to the terminal and is not tee'd, so `dtk log` will never find it.

### `dtk reset`

Clear tracking data (and optionally all dtk state):

```sh
dtk reset              # prompts for confirmation
dtk reset --force      # skips confirmation
dtk reset --all        # also removes tee logs and config file
dtk reset --all --force  # full cleanup without confirmation
```

### `dtk config`

View or modify configuration without editing the JSON file directly:

```sh
dtk config show                          # display all keys and current values (plain `dtk config` does the same)
dtk config set <key> <value>             # update a single value and save
```

Examples:

```sh
dtk config set tracking.enabled false
dtk config set tracking.retentionDays 30
dtk config set display.emoji false
dtk config set tee.mode Always
dtk config set tracking.tokenizer O200kBase
```

Returns exit code `1` with an error message if the key is unknown or the value is invalid. See [Configuration](configuration.md) for the full list of supported keys and valid values.

### `dtk doctor`

Run self-diagnostic checks:

```sh
dtk doctor
```

Reports pass/fail for four checks: dotnet SDK availability, config file load, tracking database path access, and tee directory writability. Exits `0` if all pass, `1` if any fail.

### `dtk completion`

Print a shell completion script for the given shell:

```sh
dtk completion bash
dtk completion zsh
dtk completion fish
dtk completion powershell   # also accepts: pwsh
```

**bash** — write to a dedicated file (preferred) or to the system-wide completions directory:

```sh
dtk completion bash > ~/.bash_completion
# or system-wide:
dtk completion bash > /etc/bash_completion.d/dtk
```

**zsh** — the script must be autoloaded from `$fpath`; do not source it inline in `~/.zshrc`:

```sh
mkdir -p ~/.zfunc && dtk completion zsh > ~/.zfunc/_dtk
```

Then add these two lines to `~/.zshrc` before any existing `compinit` call:

```sh
fpath=(~/.zfunc $fpath)
autoload -Uz compinit && compinit
```

**fish** — write to the completions directory:

```sh
dtk completion fish > ~/.config/fish/completions/dtk.fish
```

**PowerShell** — append to your profile:

```pwsh
dtk completion powershell >> $PROFILE
```

## Output Options

Two options work on every filtered subcommand and on `dtk pipe`. Both take a value, which must follow the option as the next token (or after `=`): `dtk dotnet test --tee out.log`, `--max-lines=40`. A missing value, or an empty one after `=` (`--tee=`), is a dtk usage error, never a project path for dotnet.

### `--tee <path>`

Keeps the run's raw output in `<path>`, in addition to the normal filtered output, as evidence of the run: both streams in arrival order, ANSI escapes stripped, no header, no size cap.

```sh
dtk dotnet test --tee test-raw.log
```

The file is created, or truncated, before `dotnet` starts: a new file is owner-only on Linux and macOS; an existing one keeps its mode, as with `>`. The parent directory must exist: dtk does not create it. If the file cannot be created, dtk prints one line (`✗ dtk: --tee cannot create <path>: <reason>`) and exits with the usage-error code (1) without running `dotnet`, so evidence is never believed saved when it was not. A failure writing it mid-run (a full disk) does not fail the run or cut the filtered output: one `⚠ --tee: could not write …` line comes before the status line. `--tee` does not depend on `tee.mode`, so it works with `Never`.

A command containing `--tee` is never auto-approved by an agent hook; see [AI Agent Setup](ai-agent-setup.md).

### `--max-lines <n>`

Caps the filtered output at `n` lines, keeping the first ones (where `| tail -n` kept the last `n`, the hook's rewrite of `| tail -n` and `| head -n` to this option gives the first `n` plus the status line): dtk lists the most important item first, the first failure or the first error file. `0`, the default, turns the cap off. The status line and the `--show-log` hint are never counted and never cut; a footer goes right before them: `… 42 more lines (dtk log build --filtered)`, which prints the whole filtered report from the saved log, or `… 42 more lines (rerun without --max-lines)` when `tee.mode` is `Never` and there is no log to point to, and under `dtk log … --filtered`, which already reads the saved log. A test run's footer carries its `--names` and `--show-output`, since the report without them lacks the lines they add: `… 3 more lines (dtk log test --filtered --names)`. It reads `(dtk log)`, the raw log, for `stryker` and `jb cleanupcode`, whose filters read a file the log does not hold, and when the filter fell back to the raw tail. The cap applies to every output dtk prints, the raw-tail fallback included. Only an integer is read as the value (`dtk: --max-lines needs a number` otherwise), so `--max-lines --filter X` is an error and `X` is never taken as a number.

A failing test run that the cap would cut lists its failures first, one line each, so the cap keeps as many different failures as fit instead of the first few in full. Twelve failures under `--max-lines 6`:

```text
FAILURES (12), one line each:
  MyTests.T1 — boom 1 (Tests.cs:1)
  MyTests.T2 — boom 2 (Tests.cs:2)
  MyTests.T3 — boom 3 (Tests.cs:3)
  MyTests.T4 — boom 4 (Tests.cs:4)
  MyTests.T5 — boom 5 (Tests.cs:5)
… 7 more lines (dtk log test --filtered)
✗ dotnet test: 12 failed, 9 passed (1 project, 0.05s)
```

Each line is the test, the one-line message the full listing prints (xUnit's `Expected`/`Actual` pair included) cut at 120 characters, and its location; `dtk log test --filtered` prints the full report. The one-line listing leaves out what `--names` and `--show-output` add. When it fits under the cap, so that no footer is printed, one line takes the footer's place and names the command that prints the full report: `… one line per failure (dtk log test --filtered --show-output)`. The full listing that `dtk log test --filtered` prints details the first 15 failures and counts the rest (`+5 more failures`); under a cap every failure has its line.

## Test options

These three options belong to `dtk dotnet test` and `dtk pipe test`. On any other subcommand they are a dtk usage error (`dtk: --names applies only to dotnet test`), not a token passed to dotnet.

### `--names`

Lists the tests that passed, grouped by class, after the failures and before the status line, one test per line under its class so that `grep` and `--max-lines` work on names:

```text
✓ SampleApp.Tests.SampleTests (3):
  Addition_ReturnsCorrectResult
  List_ContainsExpectedItems
  String_IsNotEmpty
✓ SampleApp.Tests.ParserTests (2):
  Parses_Empty
  Parses_Unicode ×4
```

A theory's cases are grouped under the method name with a `×N` count. MSTest prints no class, under VSTest as under Microsoft.Testing.Platform, so those tests group under their assembly (`✓ Alpha.Tests.dll (12):`), or under `(unknown class)` when several assemblies ran at once and the output does not say which one a test came from. Passed names appear in the output only at a higher verbosity, so dtk adds the argument for the runner in use: `--logger "console;verbosity=normal"` for VSTest, or `--output Detailed` for Microsoft.Testing.Platform, unless you already pass a console logger or `--output`. It decides the runner from the nearest `global.json` above the working directory (`"test": {"runner": "Microsoft.Testing.Platform"}` means Microsoft.Testing.Platform, no such entry means VSTest) and adds nothing when that file cannot be read, since the wrong argument would fail the run. When no names could be read, dtk prints `⚠ --names: passed test names not in the output` rather than nothing. The list has no cap of its own: use `--max-lines`.

### `--show-output`

Adds each failing test's captured console output (VSTest's `Standard Output Messages:`, Microsoft.Testing.Platform's standard and error output sections) beneath its failure, indented, at most 20 lines per test and then `… N more lines (dtk log)` (`… 1 more line` for one). Without the option that output stays dropped. (It is not called `--output`, which is `-o <dir>` to VSTest and `--output <Normal|Detailed>` to Microsoft.Testing.Platform.)

### `--fail-on-empty`

Fails a run in which no test matched: no assembly reported a single test, passed, failed or skipped. dtk exits **8**, the code Microsoft.Testing.Platform itself uses for "zero tests ran", and the status line reads `✗ dotnet test: no test matched filter FullyQualifiedName~X (Probe.dll) — --fail-on-empty`. The exit code, the tee log header and the recorded success all say 8. It fails closed, too: when dotnet exits 0 but dtk cannot read the output, so cannot confirm that a test ran, the run also exits 8, with `✗ dotnet test: output not recognized — --fail-on-empty could not confirm a test ran` (or `no output`, or, for a run in another language, `output is localized (fr) — --fail-on-empty could not confirm a test ran; run it through dtk dotnet test, or set DOTNET_CLI_UI_LANGUAGE=en`) under the raw tail. A failed run keeps its own code. Without the option dtk returns dotnet's own code, as always. A run in which every test was skipped is not empty; under Microsoft.Testing.Platform, which exits 8 for it, the status line says so without claiming a failure of matching: `⚠ dotnet test: 0 passed, 3 skipped (1 project, 0.5s) · no test ran (exit 8)`.

## Verbosity

Add `-v` / `--verbose` to a dotnet subcommand (or `dtk pipe`) to echo the resolved command line before running it. Add `--vv` instead to also dump the raw, unfiltered `dotnet` output and the elapsed time — useful when the filtered result looks wrong and you need to see what dtk actually saw. It prints all of that output, so to read the raw output of a run you already made, prefer [`dtk log`](#dtk-log):

```sh
dtk dotnet build --verbose
dtk dotnet test --vv
```

`--vv` implies everything `-v`/`--verbose` shows, plus the raw dump; the two are not combined.

## Quiet Mode

Add `-q` / `--quiet` to `dtk dotnet build`, `test`, `restore` and the other dotnet subcommands (or `dtk pipe`) to suppress DTK meta-output and forward only the filtered content. This is useful when writing output to a file or handing it to another tool:

```sh
dtk dotnet test -q > test-results.txt
```

The status line stays: every filtered run ends with one, so a `| grep` or `| tail` that does not keep the last line loses the verdict.

In quiet mode, verbosity flags (`-v`/`--verbose`, `--vv`) and `--show-log` are ignored — only the filtered command output is written.

## Passthrough Behavior

Any `dotnet` subcommand not in the supported list (build, test, restore, clean, format, list package, publish, pack, tool restore, ef migrations, ef database, stryker, jb cleanupcode) is passed through to `dotnet` unchanged:

```sh
dtk dotnet run        # runs: dotnet run
dtk dotnet watch      # runs: dotnet watch
dtk dotnet msbuild    # runs: dotnet msbuild
```

dtk reads its own options only on the supported subcommands, so `dtk dotnet tool run x --tee y` hands `--tee y` to
`x`.

## Raw Output

Set `DTK_RAW=1` to get `dotnet`'s own output, unfiltered: in the environment, or as a prefix to the command:

```sh
DTK_RAW=1 dtk dotnet test
export DTK_RAW=1
```

dtk then runs `dotnet` as a passthrough (recorded like any other, and without dtk's own `-q`, `-v` and `--show-log`). Any non-empty value except `0` and `false` turns it on. As with `--interactive` runs, `--tee` and `--fail-on-empty` are refused (`dtk: --fail-on-empty needs a filtered run, but DTK_RAW=1 is set`), and `--max-lines`, `--names` and `--show-output` are dropped with a warning.

An agent hook rewrites plain `dotnet build|test|…` to `dtk dotnet …`, and leaves alone a `dotnet` that the command asks for raw: `DTK_RAW=1 dotnet test`, `\dotnet test`, `command dotnet test` and `rtk proxy dotnet test`. Before `dotnet`, it rewrites past assignments (`CI=1 dotnet test`), shell keywords (`if`, `then`, `!`, `do`, …) and the launchers that run it here with the same `PATH` (`env`, `time`, `timeout 600`, `nice -n 10`, `nohup`, `exec`), and leaves any other word alone: `$D dotnet build`, `echo dotnet build`, `ssh host dotnet build`, `docker run … dotnet build` and `sudo dotnet build`, whose `PATH` may hold no dtk. It also leaves alone a `dotnet` whose output goes to a text filter or a file, which expects MSBuild's own lines: `dotnet build 2>&1 | grep -E "error|warn"` (or `rg`, `awk`, `sed`, `cut`) would find nothing in dtk's `(12,5) CS0029: …`, and `dotnet build > build.log` is read afterwards. A pipe into `tee` is still rewritten, since dtk's verdict is its last line. A pipe into `tail` or `head` with only a line count (`| tail -20`, `| head -n 5`, `| tail --lines=40`) ends the command: it becomes `--max-lines N` and the pipe is dropped, so the command exits with dotnet's code, not `tail`'s. The pipe stays when `tail` or `head` takes anything else (`-f`, `-c`, a file, `-n +5`), more follows the pipe or a redirection, a command substitution in its arguments (`$(…)`, backticks), the command already has `--max-lines` or `--vv`, or the run is passed through unfiltered (`--interactive`, machine-readable output, a tool's help). See [AI Agent Setup](ai-agent-setup.md).

## Interrupting a run

Ctrl-C (SIGINT) and, on Linux and macOS, SIGTERM stop a `dtk dotnet …` run without leaving `dotnet` running behind dtk:

- **Ctrl-C** at a terminal reaches `dotnet` as well as dtk. dtk gives `dotnet` up to 5 seconds to stop on its own; when it does, dtk shows the filtered output, saves the log and records the run as usual, and exits with `dotnet`'s own exit code. If `dotnet` is still running after 5 seconds, or the signal reached dtk alone, dtk stops it and every process it started, and exits with code `130`.
- **Ctrl-C with `dotnet run`, `dotnet watch`** and other interactive commands, which stay attached to the terminal (as does every passthrough command when tracking is off and `tee.mode` is `Never`): the command handles Ctrl-C itself and may take as long as it needs to shut down, so dtk waits for it without a time limit and exits with its exit code.
- **SIGTERM** (Linux and macOS only) stops `dotnet` and every process it started at once; dtk exits with code `130`. On Windows, a console close, logoff or shutdown ends dtk the default way.
- A **second** Ctrl-C or SIGTERM ends dtk immediately.

When dtk stops `dotnet` itself, it prints no filtered output and does not record the run in `dtk gain`, but it finishes the log, which shows exit code `130` and is kept like any failed run's. Other dtk commands (`gain`, `log`, `config`, …) keep the default behavior: Ctrl-C ends them at once.

## Log Files

DTK can save the raw, unfiltered command output to disk. This is controlled by the `tee.mode` configuration setting (see [Configuration](configuration.md)). By default, failed runs and the latest run of each kind are saved.

Each log file also records the full command line and working directory that produced it, alongside the output. For that reason, on Linux and macOS log files are kept owner-only (mode `0600`, in a `0700` directory). On Windows they take the permissions of the folder they are written to, by default `%LOCALAPPDATA%/dtk/tee`.

To print the log path after a command:

```sh
dtk dotnet test --show-log
```

Or retrieve a previous run's log without re-running anything: see [`dtk log`](#dtk-log) above.
