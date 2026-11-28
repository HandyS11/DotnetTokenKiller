using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DotnetTokenKiller.Application.Helpers;
using DotnetTokenKiller.Domain.Execution;
using DotnetTokenKiller.Domain.Files;
using DotnetTokenKiller.Domain.Filters;

namespace DotnetTokenKiller.Application.Filters;

/// <summary>
/// Condenses dotnet test output to a concise pass/fail summary. A test project that fails to compile
/// gets the grouped diagnostics <c>dotnet build</c> prints for it, ahead of the other projects' results,
/// and the status line of a run that compiled with warnings ends in their count and top codes. Output in another
/// language than English, which it cannot read, gets its raw tail and a status line naming the language and the fix.
/// </summary>
/// <param name="rootPath">Optional root path used to shorten file paths in stack traces and diagnostics.</param>
public sealed partial class DotnetTestFilter(string? rootPath = null) : IContextualOutputFilter
{
    private const int MaxFailures = 15;

    /// <summary>The most characters of a failure's message on its line of the compact listing.</summary>
    private const int CompactMessageMaxLen = 120;

    /// <summary>How many of a group's test names its entry lists.</summary>
    private const int MaxGroupNames = 3;

    /// <summary>The fewest characters a failure's message is shown with, however many tests failed.</summary>
    private const int MessageMaxLen = 300;

    /// <summary>The most characters a failure's message is shown with, when it is the only one.</summary>
    private const int SoleMessageMaxLen = 3000;

    /// <summary>
    /// The characters the messages of the failures shown share: each gets an equal part of it, between
    /// <see cref="MessageMaxLen"/> and <see cref="SoleMessageMaxLen"/>, so a run with one or a few failures shows
    /// a long message whole (an aggregated assertion, a container's validation errors) and one with many stays short.
    /// </summary>
    private const int MessageBudget = MaxFailures * MessageMaxLen;

    /// <summary>How many lines of a failing test's own output <c>--show-output</c> prints per test.</summary>
    private const int MaxOutputLines = 20;

    /// <summary>How many warning codes the status line names before it trails off.</summary>
    private const int MaxWarningCodes = 3;


    /// <summary>What a failure reads when Reqnroll found no binding for a step, followed by the steps.</summary>
    private const string ReqnrollPendingPrefix = "No matching step definition: ";

    /// <summary>Microsoft.Testing.Platform's exit code for a run in which zero tests ran.</summary>
    private const int MtpZeroTestsExitCode = 8;

    /// <summary>Name of the regex capture group holding a test/summary duration.</summary>
    private const string DurationGroup = "duration";

    /// <summary>What the status line of a localized run tells the reader to do.</summary>
    private const string LocalizedRemedy = "run it through dtk dotnet test, or set DOTNET_CLI_UI_LANGUAGE=en";

    /// <summary>What <c>--names</c> prints when tests passed but the output named none of them.</summary>
    private const string NamesNotInOutputLine = "\u26a0 --names: passed test names not in the output\n";

    private static readonly char[] PathSeparators = ['/', '\\'];

    private string RootPath => rootPath ?? Environment.CurrentDirectory;

    /// <summary>Applies the filter to the test output.</summary>
    /// <param name="strippedOutput">The test output to filter, with ANSI escape sequences already stripped.</param>
    /// <param name="exitCode">
    /// The process exit code; it decides the success/failure verdict, except that a summary declaring failed tests
    /// overrules a zero exit (a warning, not a pass), and that Microsoft.Testing.Platform's exit code 8 with its
    /// "Zero tests ran" verdict reads as a zero-tests warning.
    /// </param>
    public string Apply(string strippedOutput, int exitCode) =>
        Apply(strippedOutput, exitCode, FilterContext.Unknown).Output;

    /// <summary>
    /// Applies the filter to the test output and says whether the run was a "no test matched" verdict, which
    /// <c>--fail-on-empty</c> in <paramref name="context"/> turns into a failure line.
    /// </summary>
    /// <param name="strippedOutput">The test output to filter, with ANSI escape sequences already stripped.</param>
    /// <param name="exitCode">
    /// The process exit code, as for <see cref="Apply(string, int)"/>: a summary declaring failed tests overrules a
    /// zero one.
    /// </param>
    /// <param name="context">The run's context: its test options, and the files the work in progress changed.</param>
    public FilterResult Apply(string strippedOutput, int exitCode, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (string.IsNullOrEmpty(strippedOutput))
        {
            return new FilterResult(string.Empty);
        }

        var lines = strippedOutput.Split('\n');
        var state = ParseLines(lines);
        state.ShowOutput = context.Test.ShowOutput;
        state.ListNames = context.Test.Names;
        if (!context.ExitCodeGiven)
        {
            DiscardUndatedMtpFailures(state);
        }

        // The build `dotnet test` runs prints the same diagnostics `dotnet build` does, so they are read the
        // same way: a project that fails to compile, and the warnings of the ones that do, on any exit code.
        var buildReport = MsBuildDiagnosticReport.Parse(strippedOutput, RootPath, IsTestTextDiagnostic);
        var changes = new Lazy<WorkTreeChanges?>(() => buildReport.ChangesFor(context));
        var result = FormatOutput(state, exitCode, context.ExitCodeGiven, buildReport, context.Test.FailOnEmpty,
            changes);

        // A cap that would cut a rendered failure listing gets the compact one instead: every failure on one line,
        // and none of the options that add lines. A run that rendered no listing (a pass over a stray
        // failure-shaped block) keeps its output, for the pipeline's cap to cut like any other. The state is only
        // read, so the same arguments render it again.
        if (context.MaxLines > 0 && state.Failures.Count > 0 && state.FailureListingRendered
            && OutputCap.BodyLineCount(result.Output) > context.MaxLines)
        {
            state.CompactFailures = true;
            state.ShowOutput = false;
            state.ListNames = false;
            var compact = FormatOutput(state, exitCode, context.ExitCodeGiven, buildReport, context.Test.FailOnEmpty,
                changes);
            result = compact with { Condensed = true };
        }

        // Nothing recognised, and the output is not in English: the raw tail the pipeline would show, under a
        // status line that says why and what to do instead of "not recognized".
        if (result.Output.Length != 0 || LocalizedTestOutput.Detect(strippedOutput) is not { } culture)
        {
            return result;
        }

        // --fail-on-empty cannot confirm from text it cannot read that a test ran, so a zero exit fails closed:
        // reported as no test matched, which the pipeline turns into exit 8.
        var failClosed = exitCode == 0 && context.Test.FailOnEmpty;
        return new FilterResult(FormatLocalized(strippedOutput, exitCode, culture, failClosed), failClosed);
    }

    /// <summary>
    /// The output of a run dtk cannot read because it is localized: its <see cref="RawTail"/>, then a status line
    /// naming the language and the remedy. The glyph follows the exit code, as the pipeline's fallback does,
    /// except that <paramref name="failClosed"/> makes a zero exit a failure.
    /// </summary>
    /// <param name="strippedOutput">The test output.</param>
    /// <param name="exitCode">The process exit code.</param>
    /// <param name="culture">The culture <see cref="LocalizedTestOutput.Detect"/> named.</param>
    /// <param name="failClosed">Whether <c>--fail-on-empty</c> turns this zero-exit run into a failure.</param>
    private static string FormatLocalized(string strippedOutput, int exitCode, string culture, bool failClosed)
    {
        var language = $"output is localized ({culture}) \u2014";
        var status = (exitCode, failClosed) switch
        {
            (_, true) =>
                $"\u2717 dotnet test: {language} --fail-on-empty could not confirm a test ran; {LocalizedRemedy}",
            (0, _) => $"\u26a0 dotnet test: {language} {LocalizedRemedy}",
            _ => string.Create(CultureInfo.InvariantCulture,
                $"\u2717 dotnet test failed (exit {exitCode}): {language} {LocalizedRemedy}")
        };
        return $"{RawTail.Last(strippedOutput)}{status}\n";
    }

    /// <summary>
    /// Whether <paramref name="line"/> only looks like a compiler diagnostic: it has the
    /// <c>file(line,col): error …</c> shape but is not closed by MSBuild's <c>[project.csproj]</c> suffix,
    /// which every diagnostic of a <c>dotnet test</c> build carries. A test's own text has the shape
    /// without the suffix, wherever the runner prints it: a failure message, xUnit's repeat of it behind
    /// its <c>[xUnit.net hh:mm:ss.ff]</c> prefix, or the test app's standard output. Tool-level
    /// diagnostics (<c>MSBUILD : error …</c>) have no file position and are not judged here.
    /// </summary>
    /// <remarks>
    /// The cost: under the terminal logger (<c>--tl:on</c>) compile errors print without the suffix, so
    /// they are not read and such a run falls back to the raw tail, and its warnings are not counted.
    /// </remarks>
    /// <param name="line">One line of output, without its carriage return.</param>
    private static bool IsTestTextDiagnostic(string line)
    {
        return FileAnchoredDiagnosticPattern().IsMatch(line) && !ProjectSuffixPattern().IsMatch(line);
    }

    /// <summary>
    /// Drops, from a log read with no exit code given, the failures read from an MTP-style <c>failed …</c> line that
    /// carries no duration when the log holds no <c>Test run summary:</c>: nothing else then says the line is MTP's
    /// (<c>failed to pull image …, retrying</c>), and with no exit code it alone would turn a passing log into a
    /// warning. Only such a line leaves a failure without a duration, since VSTest's failure header requires one.
    /// </summary>
    /// <param name="state">The state the whole output was read into.</param>
    private static void DiscardUndatedMtpFailures(ParseState state)
    {
        if (!state.MtpRunSummarySeen)
        {
            state.Failures.RemoveAll(f => f.Duration.Length == 0);
        }
    }

    private ParseState ParseLines(string[] lines)
    {
        var state = new ParseState();
        var i = 0;
        while (i < lines.Length)
        {
            i = ParseLine(lines, i, state);
        }

        AttributeBareVsTestNames(state);
        ResolveTotals(state);
        return state;
    }

    /// <summary>
    /// Records the bare VSTest names no single "Test run for" header could vouch for when they were read: under
    /// the one assembly the whole output named (in its headers and its <c>Passed!</c>/<c>Failed!</c> summary
    /// lines), or under none when it named several, since any of them may own a name.
    /// </summary>
    /// <param name="state">The state the whole output was read into.</param>
    private static void AttributeBareVsTestNames(ParseState state)
    {
        var assembly = state.VsTestAssemblies.Count == 1 ? state.VsTestAssemblies[0] : null;
        foreach (var name in state.UnattributedVsTestNames)
        {
            state.PassedNames.Add(name, assembly);
        }
    }

    /// <summary>Parses the line at <paramref name="i"/>, and any lines that belong to it.</summary>
    /// <param name="lines">The output's lines.</param>
    /// <param name="i">The index of the line to parse.</param>
    /// <param name="state">The state accumulated so far.</param>
    /// <returns>The index of the next line to parse.</returns>
    private int ParseLine(string[] lines, int i, ParseState state)
    {
        var line = lines[i].TrimEnd('\r');

        if (TryParseSingleLine(line, state) || TryParseConsoleLoggerLine(line, state) || TryParseListLine(line, state)
            || TryParsePassedTest(lines, i, state))
        {
            return i + 1;
        }

        var mtpRunSummaryMatch = MtpRunSummaryHeaderPattern().Match(line);
        if (mtpRunSummaryMatch.Success)
        {
            return ParseMtpRunSummary(lines, i, mtpRunSummaryMatch, state);
        }

        var failedHeaderMatch = FailedTestHeaderPattern().Match(line);
        if (failedHeaderMatch.Success)
        {
            return ParseFailure(lines, i, failedHeaderMatch, state);
        }

        var mtpFailedMatch = MtpFailedTestPattern().Match(line);
        return mtpFailedMatch.Success ? ParseMtpFailure(lines, i, mtpFailedMatch, state) : i + 1;
    }

    /// <summary>Records <paramref name="line"/> when it is one of the single-line shapes: a summary or a test count.</summary>
    /// <param name="line">The line, without its carriage return.</param>
    /// <param name="state">The state accumulated so far.</param>
    /// <returns>Whether the line was recognised.</returns>
    private static bool TryParseSingleLine(string line, ParseState state)
    {
        var summaryMatch = SummaryPattern().Match(line);
        if (summaryMatch.Success)
        {
            AccumulateSummary(summaryMatch, state);
            if (SummaryAssemblyPattern().Match(line, summaryMatch.Index + summaryMatch.Length) is { Success: true } name)
            {
                AddDistinct(state.VsTestAssemblies, FileNameOf(name.Groups["name"].Value));
            }

            return true;
        }

        var testRunForMatch = VsTestRunForPattern().Match(line);
        if (testRunForMatch.Success)
        {
            var assembly = FileNameOf(testRunForMatch.Groups["path"].Value);
            AddDistinct(state.VsTestRunAssemblies, assembly);
            AddDistinct(state.VsTestAssemblies, assembly);
            return true;
        }

        var terminalLoggerSummaryMatch = TerminalLoggerSummaryPattern().Match(line);
        if (terminalLoggerSummaryMatch.Success)
        {
            AccumulateTerminalLoggerSummary(terminalLoggerSummaryMatch, state);
            return true;
        }

        var runningMatch = MtpRunningTestsPattern().Match(line);
        if (runningMatch.Success)
        {
            state.MtpAssembliesRun++;
            state.MtpAssembly = runningMatch.Groups["path"] is { Success: true } path ? FileNameOf(path.Value) : null;
            return true;
        }

        var noTestsMatch = NoTestsPattern().Match(line);
        if (!noTestsMatch.Success)
        {
            noTestsMatch = MtpAssemblyZeroTestsPattern().Match(line);
        }

        if (noTestsMatch.Success)
        {
            RecordNoTests(noTestsMatch, state);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Records an assembly that matched or ran no test, with what the line says about it: the filter
    /// expression (VSTest's "No test matches" line) and the assembly's file name. A run keeps the first
    /// filter it sees and each assembly once, in order of appearance.
    /// </summary>
    /// <param name="match">A match of <see cref="NoTestsPattern"/> or <see cref="MtpAssemblyZeroTestsPattern"/>.</param>
    /// <param name="state">The state accumulated so far.</param>
    private static void RecordNoTests(Match match, ParseState state)
    {
        state.ZeroTestsFound = true;

        if (match.Groups["filter"] is { Success: true } filter)
        {
            state.ZeroTestsFilter ??= filter.Value;
        }

        if (match.Groups["sources"] is not { Success: true } sources)
        {
            return;
        }

        var names = SourceFileNamePattern().Matches(sources.Value).Select(m => m.Value.Trim());
        state.ZeroTestsAssemblies.AddRange(names.Except(state.ZeroTestsAssemblies));
    }

    /// <summary>
    /// Records <paramref name="line"/> when it belongs to the normal/detailed console logger's run summary:
    /// <c>Test Run Successful.</c> (or <c>Failed.</c>) and, below it, <c>Passed:</c>, <c>Failed:</c>,
    /// <c>Skipped:</c> and <c>Total time:</c>. That logger prints no "Passed!" line, so the block is the
    /// assembly's only summary. Each line is read on its own, not as one contiguous block, because the
    /// block does not arrive intact: parallel projects interleave their output line by line, and VSTest
    /// writes <c>Test Run Failed.</c> to stderr, which dtk's capture appends after stdout, so a failed
    /// run's header comes after its counts. The counts are kept apart and only used once a header was seen.
    /// A <c>Test Run Aborted.</c> line, or <c>The active test run was aborted</c>, is recognised too: it counts
    /// nothing, and only marks the run's verdict as not a pass.
    /// </summary>
    /// <param name="line">The line, without its carriage return.</param>
    /// <param name="state">The state accumulated so far.</param>
    /// <returns>Whether the line was recognised.</returns>
    private static bool TryParseConsoleLoggerLine(string line, ParseState state)
    {
        var headerMatch = TestRunBlockHeaderPattern().Match(line);
        if (headerMatch.Success)
        {
            state.TestRunBlocks++;
            state.ProjectCount++;
            state.RunVerdictNotAPass |= headerMatch.Groups["verdict"].Value == "Failed";
            return true;
        }

        if (RunAbortedPattern().IsMatch(line))
        {
            state.RunVerdictNotAPass = true;
            return true;
        }

        var countMatch = TestRunCountPattern().Match(line);
        if (countMatch.Success)
        {
            AccumulateTestRunCount(countMatch, state);
            return true;
        }

        var timeMatch = TestRunTotalTimePattern().Match(line);
        if (!timeMatch.Success)
        {
            return false;
        }

        state.ConsoleLogger.DurationMs += TotalTimeToMs(
            double.Parse(timeMatch.Groups["value"].Value, CultureInfo.InvariantCulture),
            timeMatch.Groups["unit"].Value);
        return true;
    }

    private static void AccumulateTestRunCount(Match countMatch, ParseState state)
    {
        var count = int.Parse(countMatch.Groups["count"].Value, CultureInfo.InvariantCulture);
        switch (countMatch.Groups["key"].Value)
        {
            case "Passed":
                state.ConsoleLogger.Passed += count;
                break;
            case "Failed":
                state.ConsoleLogger.Failed += count;
                break;
            default:
                state.ConsoleLogger.Skipped += count;
                break;
        }
    }

    /// <summary>
    /// Records <paramref name="line"/> when it is part of a <c>--list-tests</c> listing: the
    /// <c>The following Tests are available:</c> header (one per project) or an indented test name. Parallel
    /// projects print their headers first and their names afterwards, with other lines in between, so a
    /// name is recognised by its indent anywhere after the first header, not only directly below one.
    /// </summary>
    /// <param name="line">The line, without its carriage return.</param>
    /// <param name="state">The state accumulated so far.</param>
    /// <returns>Whether the line was recognised.</returns>
    private static bool TryParseListLine(string line, ParseState state)
    {
        if (TestListHeaderPattern().IsMatch(line))
        {
            state.ListedProjects++;
            return true;
        }

        if (state.ListedProjects == 0)
        {
            return false;
        }

        var nameMatch = ListedTestNamePattern().Match(line);
        if (!nameMatch.Success)
        {
            return false;
        }

        state.ListedTests.Add(nameMatch.Groups["name"].Value);
        return true;
    }

    /// <summary>
    /// Records the line at <paramref name="i"/> when it is a passed test's result line, for <c>--names</c>: VSTest's
    /// <c>  Passed Ns.Class.Method [4 ms]</c> (normal and detailed console loggers) or Microsoft.Testing.Platform's
    /// <c>passed DisplayName (4ms)</c> (<c>--output Detailed</c>), which it follows with the indented
    /// <c>from /path/Tests.dll (net10.0|x64)</c> line that names the test's assembly.
    /// </summary>
    /// <param name="lines">The output's lines.</param>
    /// <param name="i">The index of the line to read.</param>
    /// <param name="state">The state accumulated so far.</param>
    /// <returns>Whether the line was recognised.</returns>
    private static bool TryParsePassedTest(string[] lines, int i, ParseState state)
    {
        var line = lines[i].TrimEnd('\r');
        var vsTestMatch = PassedTestHeaderPattern().Match(line);
        if (vsTestMatch.Success)
        {
            // A bare name (MSTest's) groups under its assembly: the one "Test run for" header announced so far, which
            // must be its own, since a run's header precedes its results. With none or several, it waits for the end.
            var name = vsTestMatch.Groups["name"].Value;
            if (PassedTestNames.NamesAClass(name))
            {
                state.PassedNames.Add(name, assembly: null);
            }
            else if (state.VsTestRunAssemblies.Count == 1)
            {
                state.PassedNames.Add(name, state.VsTestRunAssemblies[0]);
            }
            else
            {
                state.UnattributedVsTestNames.Add(name);
            }

            return true;
        }

        var mtpMatch = MtpPassedTestPattern().Match(line);
        if (!mtpMatch.Success)
        {
            return false;
        }

        state.PassedNames.Add(mtpMatch.Groups["name"].Value, MtpPassedTestAssembly(lines, i + 1, state));
        return true;
    }

    /// <summary>
    /// The file name of the assembly an MTP result belongs to: the one its <c>from</c> line names, among the indented
    /// lines below it; else the one the run announced with "Running tests from" when it announced only one so far
    /// (parallel test apps announce themselves first and interleave their results); else <see langword="null"/>.
    /// </summary>
    /// <param name="lines">The output's lines.</param>
    /// <param name="from">The index of the line after the result line.</param>
    /// <param name="state">The state accumulated so far.</param>
    private static string? MtpPassedTestAssembly(string[] lines, int from, ParseState state)
    {
        for (var i = from; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (line.Length == 0 || !char.IsWhiteSpace(line[0]))
            {
                break;
            }

            var fromMatch = MtpFromAssemblyPattern().Match(line);
            if (fromMatch.Success)
            {
                return FileNameOf(fromMatch.Groups["path"].Value);
            }
        }

        return state.MtpAssembliesRun == 1 ? state.MtpAssembly : null;
    }

    /// <summary>The file name of a path, whichever separator it uses (a Windows log can be piped on Linux).</summary>
    /// <param name="path">A file path.</param>
    private static string FileNameOf(string path) => path[(path.LastIndexOfAny(PathSeparators) + 1)..];

    /// <summary>Appends <paramref name="value"/> to <paramref name="values"/> unless it is already there.</summary>
    /// <param name="values">The list, in order of first appearance.</param>
    /// <param name="value">The value to add.</param>
    private static void AddDistinct(List<string> values, string value)
    {
        if (!values.Contains(value, StringComparer.Ordinal))
        {
            values.Add(value);
        }
    }

    private int ParseFailure(string[] lines, int i, Match failedHeaderMatch, ParseState state)
    {
        var testName = failedHeaderMatch.Groups["name"].Value.Trim();
        var duration = failedHeaderMatch.Groups[DurationGroup].Value;
        i++;

        // Skip "Error Message:" label
        i = SkipAdapterLines(lines, i);
        if (i < lines.Length && ErrorMessageLabelPattern().IsMatch(lines[i].TrimEnd('\r')))
        {
            i++;
        }

        var (msgLines, afterMsg) = CollectMessageLines(lines, i);
        i = afterMsg;

        // Skip "Stack Trace:" label
        i = SkipAdapterLines(lines, i);
        if (i < lines.Length && StackTraceLabelPattern().IsMatch(lines[i].TrimEnd('\r')))
        {
            i++;
        }

        var detailStart = i;
        var (sourceRef, afterStack) = FindSourceRef(lines, i);
        i = afterStack;

        var pending = ReqnrollPendingMessage(msgLines, lines, detailStart, afterStack);
        var output = CollectVsTestOutput(lines, detailStart, afterStack);
        state.Failures.Add(new FailureInfo(testName, duration, msgLines, pending, sourceRef, output));
        return i;
    }

    private int ParseMtpFailure(string[] lines, int i, Match failedMatch, ParseState state)
    {
        var testName = failedMatch.Groups["name"].Value.Trim();
        var duration = failedMatch.Groups[DurationGroup].Value.Trim();
        i++;

        // MTP has no "Error Message:"/"Stack Trace:" labels — collect the indented continuation
        // lines that follow the failure header until the next failure line, a summary, or a
        // non-indented line, pulling a source reference out of the first user stack frame we see.
        // MSTest prints the message, then "from <assembly> (<tfm>|<arch>)", then the message again
        // above the stack trace: everything after the "from" line is read for frames only. xUnit v3
        // prints "from" first and the message once after it, so a "from" line that precedes any
        // message line leaves the message open until the first stack frame, a "--- End of … ---"
        // marker or the test's captured "Standard output"/"Error output" (a timed-out test has no frame).
        var msgLines = new List<string>();
        var sourceRef = string.Empty;
        var output = new List<string>();
        var inOutput = false;
        var messageEnded = false;
        var messageFollowsFrom = false;
        while (i < lines.Length)
        {
            var current = lines[i].TrimEnd('\r');
            if (current.Length == 0 || !char.IsWhiteSpace(current[0])
                                    || MtpFailedTestPattern().IsMatch(current)
                                    || FailedTestHeaderPattern().IsMatch(current)
                                    || TerminalLoggerSummaryPattern().IsMatch(current)
                                    || SummaryPattern().IsMatch(current))
            {
                break;
            }

            if (TryCollectMtpOutput(current, output, ref inOutput))
            {
                i++;
                continue;
            }

            if (string.IsNullOrEmpty(sourceRef))
            {
                sourceRef = TryGetSourceRef(current);
            }

            if (MtpFromAssemblyPattern().IsMatch(current))
            {
                messageFollowsFrom = msgLines.Count == 0;
                messageEnded = !messageFollowsFrom;
            }
            else if (messageFollowsFrom && (StackFrameLinePattern().IsMatch(current)
                                            || MtpMessageEndPattern().IsMatch(current)))
            {
                messageEnded = true;
            }
            else if (!messageEnded && !StackFrameLinePattern().IsMatch(current)
                                   && !string.IsNullOrWhiteSpace(current))
            {
                msgLines.Add(current.Trim());
            }

            i++;
        }

        state.Failures.Add(new FailureInfo(testName, duration, msgLines, null, sourceRef, output));
        return i;
    }

    /// <summary>
    /// Takes the line of an MTP failure that belongs to the test's captured output: the header of a
    /// "Standard output"/"Error output" section, and every line after one. Blank lines are dropped.
    /// </summary>
    /// <param name="current">The failure's line, without its carriage return.</param>
    /// <param name="output">The output lines collected so far.</param>
    /// <param name="inOutput">Whether a section header was already seen.</param>
    /// <returns>Whether the line was part of the output section, and so is not a message or a stack frame.</returns>
    private static bool TryCollectMtpOutput(string current, List<string> output, ref bool inOutput)
    {
        if (!inOutput)
        {
            inOutput = MtpOutputHeaderPattern().IsMatch(current);
            return inOutput;
        }

        if (!MtpOutputHeaderPattern().IsMatch(current) && !string.IsNullOrWhiteSpace(current))
        {
            output.Add(current.Trim());
        }

        return true;
    }

    /// <summary>
    /// Reads the "Standard Output Messages:" section of a VSTest failure, the test's own output, without its
    /// blank lines.
    /// </summary>
    /// <param name="lines">The output's lines.</param>
    /// <param name="from">The index of the first line after the failure's message.</param>
    /// <param name="to">The index of the first line after the failure.</param>
    private static List<string> CollectVsTestOutput(string[] lines, int from, int to)
    {
        var output = new List<string>();
        var inOutput = false;
        for (var i = from; i < to; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (IsXunitAdapterLine(line))
            {
                continue;
            }

            if (!inOutput)
            {
                inOutput = StandardOutputLabelPattern().IsMatch(line);
            }
            else if (!string.IsNullOrWhiteSpace(line))
            {
                output.Add(line.Trim());
            }
        }

        return output;
    }

    /// <summary>
    /// Whether <paramref name="line"/> is one of the xUnit adapter's lines (<c>[xUnit.net 00:00:00.19]     Name [FAIL]</c>),
    /// which it writes to stderr: in a log that holds both streams in arrival order, one can land anywhere in a
    /// failure block, where it is none of the failure's message, stack trace or output.
    /// </summary>
    /// <param name="line">One line of output, without its carriage return.</param>
    private static bool IsXunitAdapterLine(string line) => XunitAdapterLinePattern().IsMatch(line);

    /// <summary>The index of the first line from <paramref name="i"/> that is not an xUnit adapter line.</summary>
    /// <param name="lines">The output's lines.</param>
    /// <param name="i">The index to start at.</param>
    private static int SkipAdapterLines(string[] lines, int i)
    {
        while (i < lines.Length && IsXunitAdapterLine(lines[i].TrimEnd('\r')))
        {
            i++;
        }

        return i;
    }

    private static (List<string> Lines, int NextIndex) CollectMessageLines(string[] lines, int i)
    {
        var msgLines = new List<string>();
        while (i < lines.Length)
        {
            var current = lines[i].TrimEnd('\r');
            if (IsXunitAdapterLine(current))
            {
                i++;
                continue;
            }

            if (StackTraceLabelPattern().IsMatch(current) || StandardOutputLabelPattern().IsMatch(current)
                                                          || EndsVsTestFailure(current))
            {
                break;
            }

            var trimmed = current.Trim();
            if (!string.IsNullOrEmpty(trimmed))
            {
                msgLines.Add(trimmed);
            }

            i++;
        }

        return (msgLines, i);
    }

    /// <summary>
    /// Reads the failure of a Reqnroll scenario with undefined steps. Its message is only "Test pending: No
    /// matching step definition found for one or more steps." followed by the generated binding snippet, which
    /// says nothing about which steps are missing; the steps are in the failure's standard output, each
    /// followed by a "-> No matching step definition found for the step." line.
    /// </summary>
    /// <param name="msgLines">The trimmed, non-empty lines of the failure's message.</param>
    /// <param name="lines">The output's lines.</param>
    /// <param name="from">The index of the first line after the message.</param>
    /// <param name="to">The index of the first line after the failure.</param>
    /// <returns>The message to report, or <see langword="null"/> when this is no such failure or no step was read.</returns>
    private static string? ReqnrollPendingMessage(List<string> msgLines, string[] lines, int from, int to)
    {
        if (!msgLines.Exists(l => ReqnrollPendingMessagePattern().IsMatch(l)))
        {
            return null;
        }

        var steps = new List<string>();
        string? step = null;
        var inStandardOutput = false;
        for (var i = from; i < to; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (IsXunitAdapterLine(line))
            {
                continue;
            }

            if (!inStandardOutput)
            {
                inStandardOutput = StandardOutputLabelPattern().IsMatch(line);
                continue;
            }

            var stepMatch = ReqnrollStepLinePattern().Match(line);
            if (stepMatch.Success)
            {
                step = stepMatch.Groups["step"].Value.TrimEnd();
            }
            else if (step is not null && ReqnrollUndefinedStepResultPattern().IsMatch(line))
            {
                steps.Add(step);
                step = null;
            }
        }

        return steps.Count == 0
            ? null
            : TextHelpers.Truncate(ReqnrollPendingPrefix + string.Join("; ", steps), MessageMaxLen);
    }

    private (string SourceRef, int NextIndex) FindSourceRef(string[] lines, int i)
    {
        var sourceRef = string.Empty;
        while (i < lines.Length)
        {
            var current = lines[i].TrimEnd('\r');
            if (IsXunitAdapterLine(current))
            {
                i++;
                continue;
            }

            if (EndsVsTestFailure(current))
            {
                break;
            }

            if (string.IsNullOrEmpty(sourceRef))
            {
                sourceRef = TryGetSourceRef(current);
            }

            i++;
        }

        return (sourceRef, i);
    }

    /// <summary>
    /// Whether <paramref name="line"/> starts something other than the failure being read: the next
    /// test's result line, or a summary. The minimal logger's failure is always followed by its
    /// "Failed!" line; the normal and detailed loggers follow it with more results, or with the
    /// "Test Run" block, which a failure parser reading on to the end of the output would swallow. The
    /// block's own first line ("Total tests:") ends it too, because a failed run's header is not above it.
    /// </summary>
    /// <param name="line">One line of output, without its carriage return.</param>
    private static bool EndsVsTestFailure(string line)
    {
        return FailedTestHeaderPattern().IsMatch(line)
               || PassedOrSkippedTestHeaderPattern().IsMatch(line)
               || SummaryPattern().IsMatch(line)
               || TestRunBlockHeaderPattern().IsMatch(line)
               || TestRunTotalTestsPattern().IsMatch(line);
    }

    /// <summary>
    /// Returns "<c>path:line N</c>" for a stack frame in user code, or an empty string. Frames whose
    /// file sits under "<c>/_/</c>" are skipped: that is the deterministic source root packages are
    /// built with (MSTest's own assertion frames), a path that exists on no machine.
    /// </summary>
    /// <param name="line">One line of a stack trace.</param>
    private string TryGetSourceRef(string line)
    {
        var frameMatch = StackFrameFilePattern().Match(line);
        if (!frameMatch.Success || frameMatch.Groups["file"].Value.StartsWith("/_/", StringComparison.Ordinal))
        {
            return string.Empty;
        }

        return $"{TextHelpers.ShortenPath(frameMatch.Groups["file"].Value, RootPath)}:line {frameMatch.Groups["line"].Value}";
    }

    private static int ParseMtpRunSummary(string[] lines, int i, Match headerMatch, ParseState state)
    {
        var verdict = headerMatch.Groups["verdict"].Value;
        state.MtpZeroTestsVerdict = verdict.StartsWith("Zero tests ran", StringComparison.OrdinalIgnoreCase);
        state.MtpRunSummarySeen = true;
        state.RunVerdictNotAPass |= !state.MtpZeroTestsVerdict
                                    && !verdict.StartsWith("Passed!", StringComparison.OrdinalIgnoreCase);
        i++;

        // The block's fields ("  total: 7", …, "  duration: 343ms") follow the header, after any
        // per-assembly result lines and blank lines; it ends at the first non-indented line.
        while (i < lines.Length)
        {
            var current = lines[i].TrimEnd('\r');
            if (current.Length > 0 && !char.IsWhiteSpace(current[0]))
            {
                break;
            }

            var countMatch = MtpSummaryCountPattern().Match(current);
            if (countMatch.Success)
            {
                var count = int.Parse(countMatch.Groups["count"].Value, CultureInfo.InvariantCulture);
                switch (countMatch.Groups["key"].Value.ToLowerInvariant())
                {
                    case "failed":
                        state.TotalFailed += count;
                        break;
                    case "succeeded":
                        state.TotalPassed += count;
                        break;
                    case "skipped":
                        state.TotalSkipped += count;
                        break;
                }
            }

            var durationMatch = MtpSummaryDurationPattern().Match(current);
            if (durationMatch.Success)
            {
                state.TotalDurationMs += ParseDurationToMs(durationMatch.Groups[DurationGroup].Value);
            }

            i++;
        }

        // One block covers the whole run, so the project count is the number of assemblies the run
        // announced ("Running tests from …"), at least one.
        state.ProjectCount += Math.Max(1, state.MtpAssembliesRun);
        return i;
    }

    private static void AccumulateSummary(Match summaryMatch, ParseState state)
    {
        state.TotalFailed += int.Parse(summaryMatch.Groups["failed"].Value, CultureInfo.InvariantCulture);
        state.TotalPassed += int.Parse(summaryMatch.Groups["passed"].Value, CultureInfo.InvariantCulture);
        state.TotalSkipped += int.Parse(summaryMatch.Groups["skipped"].Value, CultureInfo.InvariantCulture);

        // "< 1 ms" leaves the group empty: zero milliseconds, and exact (it is known below the second).
        var duration = summaryMatch.Groups[DurationGroup].Value;
        state.TotalDurationMs += ParseDurationToMs(duration);

        // VSTest prints whole units ("1 s", "1 m 40 s"), so only milliseconds or a decimal point tell the
        // figure is known more finely than that; a total is exact only if each summary it sums was.
        state.DurationExact &= IsExactDuration(duration);
        state.ProjectCount++;
    }

    /// <summary>
    /// Whether every part of a duration is known below the second: given in milliseconds or with a decimal
    /// point. VSTest's <c>1 s</c> and <c>1 m 40 s</c> are not; they may stand for anything up to a unit more.
    /// </summary>
    /// <param name="duration">The text of the duration, one or several parts.</param>
    private static bool IsExactDuration(string duration)
    {
        return DurationPartPattern().Matches(duration)
            .All(part => DurationFormat.IsExactReading(part.Groups["value"].Value, part.Groups["unit"].Value));
    }

    private static double ParseDurationToMs(string duration)
    {
        return DurationPartPattern().Matches(duration)
            .Sum(part => NormalizeDurationToMs(
                double.Parse(part.Groups["value"].Value, CultureInfo.InvariantCulture),
                part.Groups["unit"].Value));
    }

    private static void AccumulateTerminalLoggerSummary(Match summaryMatch, ParseState state)
    {
        var terminal = state.Terminal ??= new RunTotals();
        terminal.Failed += int.Parse(summaryMatch.Groups["failed"].Value, CultureInfo.InvariantCulture);
        terminal.Passed += int.Parse(summaryMatch.Groups["passed"].Value, CultureInfo.InvariantCulture);
        terminal.Skipped += int.Parse(summaryMatch.Groups["skipped"].Value, CultureInfo.InvariantCulture);
        var durationGroup = summaryMatch.Groups[DurationGroup];
        if (durationGroup.Success)
        {
            terminal.DurationMs += NormalizeDurationToMs(
                double.Parse(durationGroup.Value, CultureInfo.InvariantCulture),
                summaryMatch.Groups["unit"].Value);
            terminal.DurationExact &= DurationFormat.IsExactReading(durationGroup.Value, summaryMatch.Groups["unit"].Value);
        }
    }

    /// <summary>
    /// Settles the run's totals once every line has been read. The console logger's counts are added
    /// only when a "Test Run" header was seen, so a stray "Passed: 3" in a test's own output never counts.
    /// The terminal logger's whole-run totals then stand for the run: its "Test summary:" counts every
    /// assembly, so it describes the same tests as the per-assembly summaries that can appear beside it
    /// (VSTest's "Passed!" line under an explicit console logger, its "Test Run" block under the normal
    /// or detailed one), and adding both counts each test twice. The project count stays the number of
    /// per-assembly summaries seen, and is at least one.
    /// </summary>
    /// <param name="state">The parsed run.</param>
    private static void ResolveTotals(ParseState state)
    {
        if (state.TestRunBlocks > 0)
        {
            state.TotalPassed += state.ConsoleLogger.Passed;
            state.TotalFailed += state.ConsoleLogger.Failed;
            state.TotalSkipped += state.ConsoleLogger.Skipped;
            state.TotalDurationMs += state.ConsoleLogger.DurationMs;
        }

        if (state.Terminal is not { } terminal)
        {
            return;
        }

        state.TotalPassed = terminal.Passed;
        state.TotalFailed = terminal.Failed;
        state.TotalSkipped = terminal.Skipped;
        if (terminal.DurationMs > 0)
        {
            state.TotalDurationMs = terminal.DurationMs;
            state.DurationExact = terminal.DurationExact;
        }

        state.ProjectCount = Math.Max(1, state.ProjectCount);
    }

    /// <summary>
    /// The glyph a failure report would carry: <c>✗</c> for a non-zero exit, <c>⚠</c> for a zero exit whose summary
    /// declares failed tests or that was never given (<c>dtk pipe</c> without <c>--exit-code</c>, so the zero says
    /// nothing), else <see langword="null"/>: a known zero exit over a summary that declares no failed test did not
    /// fail. With no exit code given it is <c>⚠</c> for a clean log too, so it does not say the run failed: the
    /// callers' own evidence checks (a parsed build error, a declared or parsed failure) decide that. On a known zero
    /// exit a failure header alone never counts, since a passing test may print one.
    /// </summary>
    /// <param name="state">The parsed run.</param>
    /// <param name="exitCode">The run's exit code.</param>
    /// <param name="exitCodeGiven">Whether <paramref name="exitCode"/> is the run's own.</param>
    private static char? FailureGlyph(ParseState state, int exitCode, bool exitCodeGiven)
    {
        if (exitCode != 0)
        {
            return '\u2717';
        }

        return state.TotalFailed > 0 || !exitCodeGiven ? '\u26a0' : null;
    }

    private static FilterResult FormatOutput(ParseState state, int exitCode, bool exitCodeGiven,
        MsBuildDiagnosticReport buildReport, bool failOnEmpty, Lazy<WorkTreeChanges?> changes)
    {
        var elapsed = DurationFormat.Format(state.TotalDurationMs, state.DurationExact);
        var glyph = FailureGlyph(state, exitCode, exitCodeGiven);

        // A run that knows which files the work in progress changed lists their warnings right above its status line,
        // which says how many there are; a project that did not build reports its errors instead. git runs only for
        // the verdicts that carry the build's warnings.
        string Warnings() => DescribeBuildWarnings(buildReport, changes.Value);
        string ChangedWarnings() =>
            changes.Value is { } changed ? buildReport.RenderWarningsIn(changed) : string.Empty;

        // A project that did not compile never ran its tests, and says why in the same diagnostics a
        // build prints; that comes first, with whatever the other projects' tests reported after it. Only
        // a failed run can have a build failure: on a known zero exit a diagnostic-shaped line is never one; a
        // summary that declares failed tests, or no exit code given, makes the run one (glyph is then a warning).
        // Only a parsed error counts: MSBuild's declared "N Error(s)" can include one no pattern matched,
        // and a status line over an empty body would lose its cause, so such a run falls through and, with
        // nothing else to report, yields to the raw tail.
        if (glyph is { } buildGlyph && buildReport.ParsedErrorCount > 0)
        {
            return BuildFailureResult(state, buildReport, elapsed, buildGlyph, failOnEmpty, exitCodeGiven);
        }

        // A failed run (non-zero exit, a zero exit whose summary declares failures, or no exit code given) with
        // any parsed failure — from a summary or from failure headers alone (crashed host) — always renders its
        // failures, so it can never silently collapse to empty. The exception to that rule is a known zero exit:
        // there only a summary's declared failed count makes a failed run, and we never emit a FAILURES report just
        // because a stray line happened to match a failure-shaped pattern. A non-zero exit is no failure either when
        // it is MTP's exit 8 with its "Zero tests ran" verdict: that exception to the exit code's verdict is handled
        // below, by FormatZeroTests and FormatMtpAllSkipped.
        if (glyph is { } failureGlyph && (state.TotalFailed > 0 || state.Failures.Count > 0))
        {
            return new FilterResult(BeforeStatusLine(
                FormatFailures(state, elapsed, failureGlyph, warnings: Warnings()), ChangedWarnings()));
        }

        // A listing that found names wins even beside a "No test matches" line: that one is another
        // project's, and says nothing about the names that were listed.
        if (exitCode == 0 && state.ListedTests.Count > 0)
        {
            return new FilterResult(FormatTestList(state));
        }

        if (FormatZeroTests(state, exitCode, failOnEmpty) is { } zeroTests)
        {
            return new FilterResult(zeroTests, NoTestsMatched: true);
        }

        if (state.ProjectCount == 0)
        {
            // No summary and no failures parsed: nothing meaningful to condense. A non-zero exit
            // degrades to blank so FilteredRunUseCase's raw-tail fallback surfaces the real reason.
            return new FilterResult(string.Empty);
        }

        if (FormatMtpAllSkipped(state, exitCode, elapsed, Warnings) is { } allSkipped)
        {
            return new FilterResult(ChangedWarnings() + allSkipped);
        }

        if (IsNotAPass(state, exitCode, exitCodeGiven))
        {
            // Non-zero exit but the summary reported zero failures (e.g. crash after a pass summary), or no exit code
            // given over a log whose own run-level verdict is not a pass (a failed or aborted run that lists no
            // failed test): blank so the raw-tail fallback fires instead of printing a clean-looking report.
            return new FilterResult(string.Empty);
        }

        // A skipped-only run (VSTest's "Skipped!" summary) lands here too: "0 passed, N skipped".
        var skippedSuffix = state.TotalSkipped > 0
            ? $", {state.TotalSkipped} skipped"
            : string.Empty;
        return new FilterResult(
            $"{PassedNamesBlock(state)}{ChangedWarnings()}\u2713 dotnet test: {state.TotalPassed} passed{skippedSuffix} ({state.ProjectCount} project{(state.ProjectCount == 1 ? "" : "s")}, {elapsed}){WarningsOfAPassingRun(buildReport, Warnings())}\n");
    }

    /// <summary>
    /// Whether a run that declares no failed test still is not a pass: its exit code is non-zero, or, with no exit
    /// code given, the log carries a run-level verdict that is not a pass (<see cref="ParseState.RunVerdictNotAPass"/>),
    /// which the zero the filter was given in its place cannot overrule.
    /// </summary>
    /// <param name="state">The parsed run.</param>
    /// <param name="exitCode">The run's exit code.</param>
    /// <param name="exitCodeGiven">Whether <paramref name="exitCode"/> is the run's own.</param>
    private static bool IsNotAPass(ParseState state, int exitCode, bool exitCodeGiven) =>
        exitCode != 0 || (!exitCodeGiven && state.RunVerdictNotAPass);

    /// <summary>
    /// The build-warnings suffix of a passing run's status line: the count when the build raised warnings, else
    /// <c> · 0 build warnings</c> when the output shows MSBuild built projects. A <c>--no-build</c> run has no
    /// build to speak for and adds nothing.
    /// </summary>
    /// <param name="report">The run's build diagnostics.</param>
    /// <param name="described">The suffix <see cref="DescribeBuildWarnings"/> gave.</param>
    private static string WarningsOfAPassingRun(MsBuildDiagnosticReport report, string described) =>
        described.Length == 0 && report.BuiltProjectCount > 0 ? " \u00b7 0 build warnings" : described;

    /// <summary>
    /// What the status line of a run adds for the compiler warnings its build raised:
    /// <c> · 3 build warnings (CS0219×2, CS8602)</c>. The list names at most <see cref="MaxWarningCodes"/>
    /// codes, the most frequent first, with a count only where a code occurs more than once, and trails off
    /// with <c>, …</c> when more codes exist. A warning that carries no code counts toward the total but is
    /// not named, and the list is left out when no warning carries one. A run without warnings adds nothing.
    /// A <c>--list-tests</c> listing and a zero-tests verdict are no verdict on the build and do not carry it.
    /// With the files the work in progress changed known, it ends with how many of the warnings are in them:
    /// <c>, 2 in changed files</c> or <c>, none in changed files</c>. The total covers only the projects this run
    /// compiled (MSBuild repeats no warning of a project it found up to date), so it moves from run to run; that
    /// part does not.
    /// </summary>
    /// <param name="report">The run's build diagnostics.</param>
    /// <param name="changes">The files the work in progress changed, when known.</param>
    private static string DescribeBuildWarnings(MsBuildDiagnosticReport report, WorkTreeChanges? changes = null)
    {
        var total = report.WarningTotal;
        if (total == 0)
        {
            return string.Empty;
        }

        var codes = report.WarningCodes
            .Where(c => c.Code != MsBuildDiagnosticReport.NoCode)
            .ToList();
        var counted = string.Create(CultureInfo.InvariantCulture,
            $" \u00b7 {total} build warning{(total == 1 ? "" : "s")}");
        var inChanges = InChangedFiles(report, changes);
        if (codes.Count == 0)
        {
            return counted + inChanges;
        }

        var named = codes.Take(MaxWarningCodes).Select(c =>
            c.Count == 1 ? c.Code : string.Create(CultureInfo.InvariantCulture, $"{c.Code}\u00d7{c.Count}"));
        var more = codes.Count > MaxWarningCodes ? ", \u2026" : string.Empty;
        return $"{counted} ({string.Join(", ", named)}{more}){inChanges}";
    }

    /// <summary>
    /// <c>, 2 in changed files</c>, <c>, none in changed files</c>, or nothing when the changes are unknown or no
    /// warning was parsed.
    /// </summary>
    /// <param name="report">The run's build diagnostics.</param>
    /// <param name="changes">The files the work in progress changed, when known.</param>
    private static string InChangedFiles(MsBuildDiagnosticReport report, WorkTreeChanges? changes)
    {
        if (changes is null || report.WarningCodes.Count == 0)
        {
            return string.Empty;
        }

        var count = report.WarningCountIn(changes);
        return count == 0
            ? ", none in changed files"
            : string.Create(CultureInfo.InvariantCulture, $", {count} in changed files");
    }

    /// <summary>The names a <c>--list-tests</c> run listed, one per line in listed order, then its status line.</summary>
    /// <param name="state">The parsed run.</param>
    private static string FormatTestList(ParseState state)
    {
        var sb = new StringBuilder();
        foreach (var name in state.ListedTests)
        {
            sb.Append(name).Append('\n');
        }

        return sb.Append(CultureInfo.InvariantCulture,
                $"\u2713 dotnet test --list-tests: {state.ListedTests.Count} test{(state.ListedTests.Count == 1 ? "" : "s")} ({state.ListedProjects} project{(state.ListedProjects == 1 ? "" : "s")})\n")
            .ToString();
    }

    /// <summary>
    /// The report of an MTP session in which every test was skipped: MTP exits 8 with "Zero tests ran" although
    /// the tests were found, so dtk reports the skips as for VSTest's skipped-only run and keeps the exit code.
    /// Such a run is not empty and never sets <c>NoTestsMatched</c>. <see langword="null"/> for any other run.
    /// </summary>
    /// <param name="state">The parsed run.</param>
    /// <param name="exitCode">The run's exit code.</param>
    /// <param name="elapsed">The run's duration.</param>
    /// <param name="warnings">What the status line says of the build's warnings, worked out only for such a run.</param>
    private static string? FormatMtpAllSkipped(ParseState state, int exitCode, string elapsed, Func<string> warnings)
    {
        if (exitCode != MtpZeroTestsExitCode
            || state is not { MtpZeroTestsVerdict: true, TotalPassed: 0, TotalFailed: 0, TotalSkipped: > 0 })
        {
            return null;
        }

        return
            $"\u26a0 dotnet test: 0 passed, {state.TotalSkipped} skipped ({state.ProjectCount} project{(state.ProjectCount == 1 ? "" : "s")}, {elapsed}){warnings()} \u00b7 no test ran (exit {MtpZeroTestsExitCode})\n";
    }

    /// <summary>Puts <paramref name="block"/> between a report's body and its status line, its last line.</summary>
    /// <param name="report">A report ending with its status line and <c>\n</c>.</param>
    /// <param name="block">Whole lines, or an empty string.</param>
    private static string BeforeStatusLine(string report, string block)
    {
        if (block.Length == 0)
        {
            return report;
        }

        var statusLine = report.LastIndexOf('\n', report.Length - 2) + 1;
        return string.Concat(report.AsSpan(0, statusLine), block, report.AsSpan(statusLine));
    }

    /// <summary>The "0 tests found" verdict, or <see langword="null"/> when the run is not one.</summary>
    /// <param name="state">The parsed run.</param>
    /// <param name="exitCode">The run's exit code.</param>
    /// <param name="failOnEmpty">Whether <c>--fail-on-empty</c> asked for the verdict to read as a failure.</param>
    private static string? FormatZeroTests(ParseState state, int exitCode, bool failOnEmpty)
    {
        // A "nothing ran" verdict requires that no assembly produced evidence of a test.
        // ZeroTestsFound is per-assembly: in a multi-project run, one assembly matching nothing must
        // never override another's real results. Stated in full — rather than relying on the earlier
        // failure branch — so the guard is self-contained and survives a future reordering of the branches.
        // TotalSkipped: 0 is what keeps a skipped-only run (tests found, none executed) from being reported
        // as "0 tests found": its skips are evidence, and FormatOutput renders it as "0 passed, N skipped".
        var noTestEvidence = state is { TotalPassed: 0, TotalFailed: 0, TotalSkipped: 0 }
                             && state.Failures.Count == 0;
        // MTP exits 8 when zero tests ran, so exit 8 together with its run-level "Zero tests ran"
        // verdict stands in for the zero exit: that exit code means exactly this outcome, not a failure
        // to hide. Any other non-zero exit is a real failure and falls through to the raw-tail fallback.
        var zeroTestsExit = exitCode == 0 || (exitCode == MtpZeroTestsExitCode && state.MtpZeroTestsVerdict);
        if (!zeroTestsExit || !noTestEvidence || (!state.ZeroTestsFound && state.ProjectCount == 0))
        {
            return null;
        }

        var description = state.ZeroTestsFound ? DescribeNoTests(state) : "0 tests found";
        return failOnEmpty
            ? $"\u2717 dotnet test: {description} \u2014 --fail-on-empty\n"
            : $"\u26a0 dotnet test: {description}\n";
    }

    /// <summary>
    /// What the zero-tests warning says for a run whose output named a "no test" line: the filter that
    /// matched nothing, or that no test was found, plus the assemblies, whichever of them the output gave.
    /// </summary>
    /// <param name="state">The parsed run, with <see cref="ParseState.ZeroTestsFound"/> set.</param>
    private static string DescribeNoTests(ParseState state)
    {
        var assemblies = state.ZeroTestsAssemblies.Count > 0
            ? $" ({string.Join(", ", state.ZeroTestsAssemblies)})"
            : string.Empty;
        if (state.ZeroTestsFilter is { } filter)
        {
            return $"no test matched filter {filter}{assemblies}";
        }

        return assemblies.Length > 0
            ? $"no test found{assemblies}"
            : "0 tests found (no assembly matched)";
    }

    /// <summary>
    /// The result of a run with a project that did not build, from <see cref="FormatBuildFailure"/>. With no exit
    /// code given and <c>--fail-on-empty</c> set, a run that holds no evidence that a test ran (no test summary, no
    /// parsed failure) fails closed: its build errors stay listed, since they are the reason, under a <c>✗</c> line
    /// that says so, and it is reported as no test matched, which the pipeline turns into exit 8.
    /// </summary>
    /// <param name="state">The parsed run.</param>
    /// <param name="report">The build's diagnostics, with at least one parsed error.</param>
    /// <param name="elapsed">The test run's duration.</param>
    /// <param name="glyph">The status line's glyph, from <see cref="FailureGlyph"/>.</param>
    /// <param name="failOnEmpty">Whether <c>--fail-on-empty</c> is set.</param>
    /// <param name="exitCodeGiven">Whether the exit code the filter was given is the run's own.</param>
    private static FilterResult BuildFailureResult(ParseState state, MsBuildDiagnosticReport report, string elapsed,
        char glyph, bool failOnEmpty, bool exitCodeGiven)
    {
        var warnings = DescribeBuildWarnings(report);
        if (exitCodeGiven || !failOnEmpty || ATestRan(state))
        {
            return new FilterResult(FormatBuildFailure(state, report, elapsed, warnings, glyph));
        }

        return new FilterResult(string.Create(CultureInfo.InvariantCulture,
                $"{report.RenderDiagnostics()}✗ dotnet test: {DescribeBuildFailure(report)}{warnings} — --fail-on-empty could not confirm a test ran (exit {ExitCodes.NoTestsMatched})\n"),
            NoTestsMatched: true);
    }

    /// <summary>Whether the output shows that a test ran: a test summary, a declared failed count or a parsed failure.</summary>
    /// <param name="state">The parsed run.</param>
    private static bool ATestRan(ParseState state) =>
        state.ProjectCount > 0 || state.TotalFailed > 0 || state.Failures.Count > 0;

    /// <summary>
    /// The report of a build that failed: the diagnostics a <c>dotnet build</c> would print, then the
    /// failed tests of the projects that did build, if any, and the status line, last.
    /// </summary>
    /// <param name="state">The parsed run.</param>
    /// <param name="report">The build's diagnostics, with at least one error.</param>
    /// <param name="elapsed">The test run's duration.</param>
    /// <param name="warnings">What the status line says of the build's warnings, from <see cref="DescribeBuildWarnings"/>.</param>
    /// <param name="glyph">The status line's glyph, from <see cref="FailureGlyph"/>.</param>
    private static string FormatBuildFailure(ParseState state, MsBuildDiagnosticReport report, string elapsed,
        string warnings, char glyph)
    {
        var diagnostics = report.RenderDiagnostics();
        var buildFailure = DescribeBuildFailure(report);
        if (ATestRan(state))
        {
            return diagnostics + FormatFailures(state, elapsed, glyph, buildFailure, warnings);
        }

        return $"{diagnostics}{glyph} dotnet test: {buildFailure}{warnings}\n";
    }

    /// <summary>What did not build, as the status line says it: <c>1 project did not build (34 errors)</c>.</summary>
    /// <param name="report">The build's diagnostics, with at least one error.</param>
    private static string DescribeBuildFailure(MsBuildDiagnosticReport report)
    {
        var errors = $"{report.ErrorTotal} error{(report.ErrorTotal == 1 ? "" : "s")}";

        // An error that names no project (a tool-level one) leaves nothing to count, and "0 projects did
        // not build" would read as a contradiction.
        if (report.FailedProjectCount == 0)
        {
            return $"build failed ({errors})";
        }

        return $"{report.FailedProjectCount} project{(report.FailedProjectCount == 1 ? "" : "s")} did not build ({errors})";
    }

    /// <summary>
    /// The failed tests, then the status line. When <paramref name="buildFailure"/> is given, the run
    /// also had a project that did not build: it joins the counts on the status line, and a run in which
    /// no test failed has no failures block.
    /// </summary>
    /// <param name="state">The parsed run.</param>
    /// <param name="elapsed">The test run's duration.</param>
    /// <param name="glyph">The status line's glyph, from <see cref="FailureGlyph"/>.</param>
    /// <param name="buildFailure">What did not build, or <see langword="null"/> when everything did.</param>
    /// <param name="warnings">What the status line says of the build's warnings, from <see cref="DescribeBuildWarnings"/>.</param>
    private static string FormatFailures(ParseState state, string elapsed, char glyph, string? buildFailure = null,
        string warnings = "")
    {
        // When a summary is present, its failed count is authoritative; when the host crashed before
        // printing one, fall back to the number of failure headers we actually parsed.
        var failedCount = Math.Max(state.TotalFailed, state.Failures.Count);

        var sb = new StringBuilder();
        if (failedCount > 0)
        {
            AppendFailureBlock(sb, state, failedCount);
        }

        sb.Append(PassedNamesBlock(state));

        // Only show the "(N projects, elapsed)" context when a summary was actually parsed. Without
        // one (crashed host), ProjectCount and elapsed are both 0, and "(0 projects, 0.00s)" reads
        // as a real — but bogus — measurement.
        var context = string.Empty;
        if (state.ProjectCount > 0)
        {
            var projectWord = state.ProjectCount == 1 ? "project" : "projects";
            context = $" ({state.ProjectCount} {projectWord}, {elapsed})";
        }

        var buildSuffix = buildFailure is null ? string.Empty : $" \u00b7 {buildFailure}";
        sb.AppendLine(CultureInfo.InvariantCulture,
            $"{glyph} dotnet test: {failedCount} failed, {state.TotalPassed} passed{(state.TotalSkipped > 0 ? $", {state.TotalSkipped} skipped" : string.Empty)}{buildSuffix}{context}{warnings}");

        // Normalize to '\n' so failure output matches the success paths (which use explicit '\n')
        // and stays identical across platforms; StringBuilder.AppendLine emits '\r\n' on Windows.
        return sb.ToString().ReplaceLineEndings("\n");
    }

    /// <summary>
    /// What <c>--names</c> adds above the status line: the passed tests by class, or, when tests passed but the output
    /// named none of them (the minimal logger, an unknown runner), one line saying so. Nothing without the flag or
    /// when no test passed, since there is then no name to miss.
    /// </summary>
    /// <param name="state">The parsed run.</param>
    private static string PassedNamesBlock(ParseState state)
    {
        if (!state.ListNames)
        {
            return string.Empty;
        }

        if (!state.PassedNames.IsEmpty)
        {
            return state.PassedNames.Render();
        }

        return state.TotalPassed > 0 ? NamesNotInOutputLine : string.Empty;
    }

    private static void AppendFailureBlock(StringBuilder sb, ParseState state, int failedCount)
    {
        state.FailureListingRendered = true;
        if (state.CompactFailures)
        {
            AppendCompactFailures(sb, state, failedCount);
            return;
        }

        sb.AppendLine(CultureInfo.InvariantCulture, $"FAILURES ({failedCount}):");

        var shown = GroupFailures(state.Failures, state.ShowOutput).Take(MaxFailures).ToList();
        var allNames = state.Failures.Count <= MaxFailures;
        var messageMaxLen = Math.Clamp(MessageBudget / Math.Max(shown.Count, 1), MessageMaxLen, SoleMessageMaxLen);
        foreach (var group in shown)
        {
            var f = group.Members[0];
            var heading = group.Members.Count == 1
                ? string.Create(CultureInfo.InvariantCulture, $"  {f.TestName} [{f.Duration}]")
                : string.Create(CultureInfo.InvariantCulture,
                    $"  {group.Members.Count} failed the same way: {DescribeGroupNames(group, allNames)}");
            sb.AppendLine(heading)
                .AppendLine(CultureInfo.InvariantCulture,
                    $"    {f.PresetMessage ?? CompactMessage(f.MessageLines, messageMaxLen)}");
            if (!string.IsNullOrEmpty(f.SourceRef))
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"    at {f.SourceRef}");
            }

            if (state.ShowOutput && f.Output.Count > 0)
            {
                AppendOutput(sb, f.Output);
            }
        }

        var notShown = state.Failures.Count - shown.Sum(g => g.Members.Count);
        if (notShown > 0)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"+{notShown} more failures");
        }
    }

    /// <summary>
    /// One line per failure or group of failures, all of them: <c>  {name} — {message} ({file}:{line})</c>, the
    /// message and the location left out when the failure has none. The cap's own footer counts what it cuts.
    /// </summary>
    /// <param name="sb">Where the lines go.</param>
    /// <param name="state">The parsed run.</param>
    /// <param name="failedCount">The number of failed tests.</param>
    private static void AppendCompactFailures(StringBuilder sb, ParseState state, int failedCount)
    {
        sb.AppendLine(CultureInfo.InvariantCulture, $"FAILURES ({failedCount}), one line each:");
        var allNames = state.Failures.Count <= MaxFailures;
        foreach (var group in GroupFailures(state.Failures, false))
        {
            var f = group.Members[0];
            var heading = group.Members.Count == 1
                ? f.TestName
                : string.Create(CultureInfo.InvariantCulture,
                    $"{group.Members.Count} failed the same way: {DescribeGroupNames(group, allNames)}");
            var message = f.PresetMessage is { } preset
                ? TextHelpers.Truncate(preset, CompactMessageMaxLen)
                : CompactMessage(f.MessageLines, CompactMessageMaxLen);
            sb.Append("  ").Append(heading);
            if (message.Length > 0)
            {
                sb.Append(" \u2014 ").Append(message);
            }

            if (!string.IsNullOrEmpty(f.SourceRef))
            {
                sb.Append(" (").Append(CompactLocation(f.SourceRef)).Append(')');
            }

            sb.AppendLine();
        }
    }

    /// <summary>
    /// A source reference as <c>File.cs:11</c>: what follows its last path separator, with <c>:line </c> as
    /// <c>:</c>.
    /// </summary>
    /// <param name="sourceRef">A reference such as <c>samples/X/File.cs:line 11</c>.</param>
    private static string CompactLocation(string sourceRef)
    {
        var name = sourceRef[(sourceRef.AsSpan().LastIndexOfAny('/', '\\') + 1)..];
        return name.Replace(":line ", ":", StringComparison.Ordinal);
    }

    /// <summary>
    /// The failures that share a message and a location (and, under <c>--show-output</c>, an output) as one entry
    /// each: the groups of two or more first, the largest first and ties by first appearance, then the single
    /// failures in order of appearance.
    /// </summary>
    /// <param name="failures">The failures, in order of appearance.</param>
    /// <param name="showOutput">Whether the output of each test is shown, which then tells failures apart.</param>
    private static List<FailureGroup> GroupFailures(IReadOnlyList<FailureInfo> failures, bool showOutput)
    {
        var byKey = new Dictionary<(string Message, string SourceRef, string Output), List<FailureInfo>>();
        List<List<FailureInfo>> ordered = [];
        foreach (var failure in failures)
        {
            // Without a location, the same message may come from different places (an assembly without PDBs).
            if (ShowsNoLocation(failure))
            {
                ordered.Add([failure]);
                continue;
            }

            var key = GroupKey(failure, showOutput);
            if (!byKey.TryGetValue(key, out var members))
            {
                members = [];
                byKey[key] = members;
                ordered.Add(members);
            }

            members.Add(failure);
        }

        // OrderBy is stable, so ties keep their order of appearance.
        return
        [
            .. ordered.Where(m => m.Count > 1).OrderByDescending(m => m.Count).Select(m => new FailureGroup(m)),
            .. ordered.Where(m => m.Count == 1).Select(m => new FailureGroup(m))
        ];
    }

    private static bool ShowsNoLocation(FailureInfo failure) => string.IsNullOrEmpty(failure.SourceRef);

    private static (string Message, string SourceRef, string Output) GroupKey(FailureInfo failure, bool showOutput) =>
        (failure.PresetMessage ?? string.Join('\n', failure.MessageLines),
            failure.SourceRef,
            showOutput ? string.Join('\n', failure.Output) : string.Empty);

    /// <summary>
    /// The distinct test names of a group, each with its count when it failed more than once: all of them, or the
    /// first three and the number left out.
    /// </summary>
    /// <param name="group">A group of two or more failures.</param>
    /// <param name="allNames">Whether every name is listed (the run has no more failures than the entry limit).</param>
    private static string DescribeGroupNames(FailureGroup group, bool allNames)
    {
        // GroupBy keeps the order of first appearance.
        var counts = group.Members.GroupBy(m => m.TestName, StringComparer.Ordinal).ToList();
        var limit = allNames ? counts.Count : MaxGroupNames;
        var shown = counts.Take(limit)
            .Select(c => c.Count() > 1 ? $"{c.Key} \u00d7{c.Count().ToString(CultureInfo.InvariantCulture)}" : c.Key);
        var more = counts.Count - limit;
        return more > 0
            ? $"{string.Join(", ", shown)} +{more.ToString(CultureInfo.InvariantCulture)} more"
            : string.Join(", ", shown);
    }

    private static void AppendOutput(StringBuilder sb, IReadOnlyList<string> output)
    {
        sb.AppendLine("    output:");
        foreach (var line in output.Take(MaxOutputLines))
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"      {line}");
        }

        var hidden = output.Count - MaxOutputLines;
        if (hidden > 0)
        {
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"      \u2026 {hidden} more {(hidden == 1 ? "line" : "lines")} (dtk log)");
        }
    }

    /// <summary>
    /// Joins a failure's message lines into the one line the report prints. An xUnit assertion with an
    /// <c>Expected:</c>/<c>Actual:</c> pair keeps its <c>Assert.…</c> header and its <c>↓ (pos N)</c> pointer; a
    /// nested exception keeps its innermost <c>---- Type : message</c> segment, the usual real cause, up to
    /// two thirds of <paramref name="maxLen"/>.
    /// </summary>
    /// <param name="lines">The trimmed, non-empty lines of the message.</param>
    /// <param name="maxLen">The most characters the line may take, before the ellipsis of a cut.</param>
    private static string CompactMessage(IReadOnlyList<string> lines, int maxLen)
    {
        if (lines.Count == 0)
        {
            return string.Empty;
        }

        var expectedLine = lines.FirstOrDefault(l => l.StartsWith("Expected:", StringComparison.OrdinalIgnoreCase));
        var actualLine = lines.FirstOrDefault(l => l.StartsWith("Actual:", StringComparison.OrdinalIgnoreCase));
        if (expectedLine != null && actualLine != null)
        {
            return CompactAssertion(lines, expectedLine, actualLine, maxLen);
        }

        return CompactNested(lines, maxLen);
    }

    /// <summary>
    /// Renders <c>{header} at pos N — Expected: …, Actual: …</c>. The header is the first line when it starts
    /// with <c>Assert.</c>; the position comes from xUnit's <c>↓ (pos N)</c> line and is only kept with a header.
    /// The padding xUnit puts after <c>Actual:</c> to line the values up is collapsed to one space.
    /// </summary>
    /// <param name="lines">The message lines.</param>
    /// <param name="expectedLine">The line starting with <c>Expected:</c>.</param>
    /// <param name="actualLine">The line starting with <c>Actual:</c>.</param>
    /// <param name="maxLen">The most characters the line may take, before the ellipsis of a cut.</param>
    private static string CompactAssertion(IReadOnlyList<string> lines, string expectedLine, string actualLine,
        int maxLen)
    {
        var pair = $"{CollapsePadding(expectedLine)}, {CollapsePadding(actualLine)}";
        if (!lines[0].StartsWith("Assert.", StringComparison.Ordinal))
        {
            return TextHelpers.Truncate(pair, maxLen);
        }

        var pointer = lines.Select(l => AssertionPositionPattern().Match(l)).FirstOrDefault(m => m.Success);
        var position = pointer is null ? string.Empty : $" at pos {pointer.Groups["pos"].Value}";
        return TextHelpers.Truncate($"{lines[0]}{position} — {pair}", maxLen);
    }

    private static string CollapsePadding(string labelledLine) =>
        LabelPaddingPattern().Replace(labelledLine, "${label}: ");

    /// <summary>
    /// Joins the lines with spaces. A message longer than the budget that nests exceptions (xUnit's
    /// <c>---- Type : message</c> lines) keeps its last such segment whole, capped at
    /// two thirds of <paramref name="maxLen"/>, and truncates what comes before it to the rest of the budget.
    /// </summary>
    /// <param name="lines">The message lines.</param>
    /// <param name="maxLen">The most characters the line may take, before the ellipsis of a cut.</param>
    private static string CompactNested(IReadOnlyList<string> lines, int maxLen)
    {
        var joined = string.Join(" ", lines);
        if (joined.Length <= maxLen)
        {
            return joined;
        }

        var innerIndex = LastInnerExceptionLine(lines);
        if (innerIndex <= 0)
        {
            return TextHelpers.Truncate(joined, maxLen);
        }

        var inner = TextHelpers.Truncate(string.Join(" ", lines.Skip(innerIndex)), maxLen * 2 / 3);
        var outer = TextHelpers.Truncate(string.Join(" ", lines.Take(innerIndex)), maxLen - inner.Length - 1);
        return $"{outer} {inner}";
    }

    /// <summary>The index of the last <c>---- Type : message</c> line, or <c>-1</c>.</summary>
    /// <param name="lines">The message lines.</param>
    private static int LastInnerExceptionLine(IReadOnlyList<string> lines)
    {
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            if (InnerExceptionLinePattern().IsMatch(lines[i]))
            {
                return i;
            }
        }

        return -1;
    }

    private static double NormalizeDurationToMs(double value, string unit)
    {
        return unit.ToLowerInvariant() switch
        {
            "ms" => value,
            "s" => value * 1_000,
            "m" => value * 60_000,
            "h" => value * 3_600_000,
            _ => value
        };
    }

    /// <summary>Converts the console logger's <c>Total time: 0.4813 Seconds</c> to milliseconds.</summary>
    /// <param name="value">The number.</param>
    /// <param name="unit">The logger's unit word: Seconds, Minutes, Hours or Days.</param>
    private static double TotalTimeToMs(double value, string unit)
    {
        return unit switch
        {
            "Seconds" => value * 1_000,
            "Minutes" => value * 60_000,
            "Hours" => value * 3_600_000,
            _ => value * 86_400_000
        };
    }

    // Summary: "Passed! - Failed: 0, Passed: 17, Skipped: 0, Total: 17, Duration: 89 ms - File.dll"
    // VSTest opens it with "Skipped!" when every test of the project was skipped.
    // Duration may be a single unit ("89 ms") or multi-part ("1 m 2 s", "1 h 3 m 4 s"), or "< 1 ms" for a
    // run under a millisecond, which leaves the duration group unset: it adds nothing to the total.
    [GeneratedRegex(
        @"(?:Passed|Failed|Skipped)!\s+-\s+Failed:\s+(?<failed>\d+),\s+Passed:\s+(?<passed>\d+),\s+Skipped:\s+(?<skipped>\d+),\s+Total:\s+\d+,\s+Duration:\s+(?:< 1 ms|(?<duration>[\d.]+ (?:ms|s|m|h)(?: [\d.]+ (?:ms|s|m|h))*))",
        RegexOptions.IgnoreCase)]
    private static partial Regex SummaryPattern();

    // The normal and detailed console loggers print no "Passed!" line. Their run summary is
    //   Test Run Successful.        (or "Test Run Failed.")
    //   Total tests: 5
    //        Passed: 4
    //        Failed: 1              (only when there are failures)
    //       Skipped: 1              (only when there are skips)
    //    Total time: 0.4813 Seconds
    // "Total tests" is not read: the three counts below it already sum to it.
    [GeneratedRegex(@"^Test Run (?<verdict>Successful|Failed)\.\s*$")]
    private static partial Regex TestRunBlockHeaderPattern();

    // A run VSTest aborted: the console logger's "Test Run Aborted." in place of the block header above, or
    // "The active test run was aborted. Reason: Test host process crashed …".
    [GeneratedRegex(@"^Test Run Aborted\.\s*$|The active test run was aborted")]
    private static partial Regex RunAbortedPattern();

    // "Test run for /dir/bin/Debug/net10.0/App.Tests.dll (.NETCoreApp,Version=v10.0)": VSTest's header above one
    // assembly's results.
    [GeneratedRegex(@"^Test run for\s(?<path>.+\.(?i:dll|exe))(?:\s\([^)]*\))?\s*$")]
    private static partial Regex VsTestRunForPattern();

    // What follows a SummaryPattern match: " - App.Tests.dll (net10.0)", the assembly the summary closes.
    [GeneratedRegex(@"\G\s+-\s+(?<name>\S.*?\.(?i:dll|exe))(?:\s\([^)]*\))?\s*$")]
    private static partial Regex SummaryAssemblyPattern();

    [GeneratedRegex("^Total tests:")]
    private static partial Regex TestRunTotalTestsPattern();

    [GeneratedRegex(@"^\s+(?<key>Passed|Failed|Skipped):\s+(?<count>\d+)\s*$")]
    private static partial Regex TestRunCountPattern();

    // The logger picks one unit by magnitude; Seconds is the only one a normal run reaches.
    [GeneratedRegex(@"^\s*Total time:\s+(?<value>\d+(?:\.\d+)?)\s+(?<unit>Days|Hours|Minutes|Seconds)\s*$")]
    private static partial Regex TestRunTotalTimePattern();

    // "  Passed Namespace.Class.Method [4 ms]" or "  Skipped Namespace.Class.Method [1 ms]": a finished
    // test's result line under the normal and detailed console loggers (the same duration shapes as a failure's).
    [GeneratedRegex(@"^\s+(?:Passed|Skipped)\s+.+?\s+\[(?:< )?[\d.]+ (?:ms|s|m(?: \d+ s)?)\]\s*$")]
    private static partial Regex PassedOrSkippedTestHeaderPattern();

    // The passed test's result line alone, with its name: "  Passed Ns.ParserTests.Parses(value: 1.5) [< 1 ms]".
    [GeneratedRegex(@"^\s+Passed\s+(?<name>.+?)\s+\[(?:< )?[\d.]+ (?:ms|s|m(?: \d+ s)?)\]\s*$")]
    private static partial Regex PassedTestHeaderPattern();

    // `--list-tests`: "The following Tests are available:" once per project, then each test's name indented
    // by four spaces. Parallel projects print all their headers before any name.
    [GeneratedRegex(@"^The following Tests are available:\s*$")]
    private static partial Regex TestListHeaderPattern();

    [GeneratedRegex(@"^ {4}(?<name>\S.*?)\s*$")]
    private static partial Regex ListedTestNamePattern();

    // A single "<number> <unit>" pair within a possibly multi-part duration string: VSTest spaces
    // the unit ("1 m 2 s"), MTP does not ("1m 02s 500ms").
    [GeneratedRegex(@"(?<value>[\d.]+)\s*(?<unit>ms|s|m|h)", RegexOptions.IgnoreCase)]
    private static partial Regex DurationPartPattern();

    // "  Failed FullyQualifiedTestName [12 ms]", "[< 1 ms]", "[1 s]", or "[1 m 30 s]".
    // The full duration (number + unit) is captured so slow, second/minute-scale tests survive.
    [GeneratedRegex(@"^\s+Failed\s+(?<name>.+?)\s+\[(?<duration>(?:< )?[\d.]+ (?:ms|s|m(?: \d+ s)?))\]\s*$")]
    private static partial Regex FailedTestHeaderPattern();

    // Microsoft.Testing.Platform failure line: "failed TestDisplayName (12ms)". The display name
    // may hold spaces and parentheses (a data row: "failed Add (1, 2) (3ms)"); the duration is the
    // trailing parenthesized group that starts with a digit.
    [GeneratedRegex(@"^failed\s+(?<name>.+?)(?:\s+\((?<duration>\d[\dhms. ]*)\))?\s*$")]
    private static partial Regex MtpFailedTestPattern();

    // MTP: the "from <assembly> (<tfm>|<arch>)" line between a failure's message and its stack trace, and under a
    // passed or skipped test's result line with --output Detailed.
    [GeneratedRegex(@"^\s+from\s(?<path>.+\.(?:dll|exe))(?:\s\([^)]*\))?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex MtpFromAssemblyPattern();

    // MTP, --output Detailed: "passed DisplayName (4ms)". MSTest's display name is the bare method, with a data row's
    // arguments ("passed Parses (1.5) (0ms)"); xUnit v3's is the full name ("passed Ns.Class.Parses(value: 1.5) (0ms)").
    // The duration is the trailing parenthesized group that starts with a digit.
    [GeneratedRegex(@"^passed\s+(?<name>.+?)\s+\(\d[\dhms. ]*\)\s*$")]
    private static partial Regex MtpPassedTestPattern();

    // MTP, xUnit v3: what ends a failure message that follows the "from" line besides a stack frame: the
    // "--- End of stack trace from previous location ---" marker and the "Standard output"/"Error output"
    // section headers of the test's captured output.
    [GeneratedRegex(@"^\s+(?:--- End of .+ ---|(?:Standard|Error) output)\s*$")]
    private static partial Regex MtpMessageEndPattern();

    // MTP: the "Standard output" / "Error output" section headers of a failure's captured output.
    [GeneratedRegex(@"^\s+(?:Standard|Error) output\s*$")]
    private static partial Regex MtpOutputHeaderPattern();

    // MTP: "Running tests from /path/Tests.dll (net10.0|x64)", one per test assembly run.
    [GeneratedRegex(@"^Running tests from\s(?:(?<path>.+\.(?i:dll|exe))(?:\s\([^)]*\))?\s*$)?")]
    private static partial Regex MtpRunningTestsPattern();

    // MTP: an assembly that ran nothing, "/path/Tests.dll (net10.0|x64) Zero tests ran (160ms)". The
    // sources group holds the file name, which may hold spaces; starting only at the line start or after
    // a separator keeps the scan linear on a long line.
    [GeneratedRegex(@"(?:^|[/\\])(?<sources>[^/\\]+\.(?:dll|exe))\s\([^)]*\)\s+Zero tests ran\b", RegexOptions.IgnoreCase)]
    private static partial Regex MtpAssemblyZeroTestsPattern();

    // MTP run summary header: "Test run summary: Passed!", "Failed!" or "Zero tests ran". Its fields
    // follow on indented lines.
    [GeneratedRegex(@"^Test run summary:\s*(?<verdict>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex MtpRunSummaryHeaderPattern();

    // MTP run summary count field: "  failed: 1", "  succeeded: 5", "  skipped: 1".
    [GeneratedRegex(@"^\s+(?<key>failed|succeeded|skipped):\s*(?<count>\d+)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex MtpSummaryCountPattern();

    // MTP run summary duration field: "  duration: 343ms", "  duration: 1m 02s 500ms".
    [GeneratedRegex(@"^\s+duration:\s*(?<duration>\d.*?)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex MtpSummaryDurationPattern();

    // VSTest-mode `dotnet test` under the MSBuild terminal logger (--tl:on, or an interactive
    // terminal) prints a one-line summary; confirmed with the .NET 10.0.401 SDK:
    // "Test summary: total: 10, failed: 1, succeeded: 9, skipped: 0, duration: 2.3s"
    [GeneratedRegex(
        @"^Test summary: total: (?<total>\d+), failed: (?<failed>\d+), succeeded: (?<passed>\d+), skipped: (?<skipped>\d+)(?:, duration: (?<duration>[\d.]+)\s*(?<unit>ms|s|m|h))?",
        RegexOptions.IgnoreCase)]
    private static partial Regex TerminalLoggerSummaryPattern();

    // The position and level of a compiler diagnostic, "(7,32): error": the shape of "file(7,32): error CS0029: ...".
    [GeneratedRegex(@"\(\d+,\d+\):\s+(?:error|warning)\s")]
    private static partial Regex FileAnchoredDiagnosticPattern();

    // MSBuild closes every diagnostic with the project that raised it: "... [/path/A.csproj]", or
    // "... [/path/A.csproj::TargetFramework=net8.0]" when a multi-targeted build re-reports it. Also
    // .fsproj, .vbproj and .proj.
    [GeneratedRegex(@"\.[A-Za-z]*proj(?:::[^\]]*)?\]\s*$")]
    private static partial Regex ProjectSuffixPattern();

    // Stack frame with CS file: "   at Class.Method() in /path/to/File.cs:line 42" (VSTest) or
    // "    at Class.Method() in /path/to/File.cs:42" (MTP).
    [GeneratedRegex(@"in (?<file>.+\.cs):(?:line )?(?<line>\d+)")]
    private static partial Regex StackFrameFilePattern();

    // Any stack frame line, with or without a source file: "    at Class.Method()".
    [GeneratedRegex(@"^\s+at\s+\S")]
    private static partial Regex StackFrameLinePattern();

    // "[xUnit.net 00:00:00.19]     Name [FAIL]"
    [GeneratedRegex(@"^\[xUnit\.net \d{2}:\d{2}:\d{2}\.\d+\]")]
    private static partial Regex XunitAdapterLinePattern();

    // "  Error Message:"
    [GeneratedRegex(@"^\s+Error Message:\s*$")]
    private static partial Regex ErrorMessageLabelPattern();

    // "  Stack Trace:"
    [GeneratedRegex(@"^\s+Stack Trace:\s*$")]
    private static partial Regex StackTraceLabelPattern();

    // "  Standard Output Messages:", the section of a failure that holds the test's own output.
    [GeneratedRegex(@"^\s+Standard Output Messages:\s*$")]
    private static partial Regex StandardOutputLabelPattern();

    // Reqnroll's failure message for a scenario with steps that no binding matches, behind the exception type:
    // "Reqnroll.xUnit.ReqnrollPlugin.XUnitPendingStepException : Test pending: No matching step definition found
    // for one or more steps."
    [GeneratedRegex(@"\bNo matching step definition found for one or more steps\b")]
    private static partial Regex ReqnrollPendingMessagePattern();

    // A step in Reqnroll's trace of the scenario, as written in the feature, with the keyword: " When the numbers
    // are added". One space of indent; its table or doc string argument has three, and its result line " -> …"
    // starts with the arrow.
    [GeneratedRegex(@"^ (?<step>(?!->)\S.*)$")]
    private static partial Regex ReqnrollStepLinePattern();

    // The result line of a step no binding matches: " -> No matching step definition found for the step. Use the
    // following code to create one:".
    [GeneratedRegex(@"^\s*->\s+No matching step definition found for the step\b")]
    private static partial Regex ReqnrollUndefinedStepResultPattern();

    // xUnit's pointer above the Expected/Actual pair of a collection or string diff: "↓ (pos 9)". The arrow
    // below the pair ("↑ (pos 9)") repeats it and is not read.
    [GeneratedRegex(@"^\u2193\s*\(pos (?<pos>\d+)\)$")]
    private static partial Regex AssertionPositionPattern();

    // The padding xUnit puts after "Actual:" so that its value lines up with Expected's.
    [GeneratedRegex(@"^(?<label>Expected|Actual):[ \t]+", RegexOptions.IgnoreCase)]
    private static partial Regex LabelPaddingPattern();

    // xUnit's nested exception: "---- Inner : message", with four more dashes per level of nesting.
    [GeneratedRegex(@"^-{4,} \S")]
    private static partial Regex InnerExceptionLinePattern();

    // Zero tests: VSTest's "No test matches the given testcase filter `<expression>` in <assemblies>" or
    // "No test is available in <assemblies>. Make sure that test discoverer & executors are registered…".
    // The filter and sources groups are optional: the bare phrases still count as a zero-tests line.
    [GeneratedRegex(
        @"No test matches the given testcase filter(?:\s+`(?<filter>.+)`\s+in\s+(?<sources>.+))?|No test is available(?:\s+in\s+(?<sources>.+?)(?:\.\s+Make sure|\.?$))?",
        RegexOptions.IgnoreCase)]
    private static partial Regex NoTestsPattern();

    // An assembly's file name in the paths a VSTest line names, "/dir/A.Tests.dll" or "C:\dir\A.Tests.dll":
    // what follows the last path separator, up to the extension (a comma ends one path in a list).
    [GeneratedRegex(@"[^/\\,]+\.(?:dll|exe)", RegexOptions.IgnoreCase)]
    private static partial Regex SourceFileNamePattern();

    private sealed class ParseState
    {
        public List<FailureInfo> Failures { get; } = [];

        /// <summary>Whether <c>--show-output</c> asked for each failure's captured output.</summary>
        public bool ShowOutput { get; set; }

        /// <summary>Whether the failures are listed one per line, because the cap would cut the full listing.</summary>
        public bool CompactFailures { get; set; }

        /// <summary>Whether a rendering of this run wrote a failure listing, which a cap may then condense.</summary>
        public bool FailureListingRendered { get; set; }

        /// <summary>Whether <c>--names</c> asked for the passed tests by class.</summary>
        public bool ListNames { get; set; }

        /// <summary>The passed tests the output named, for <c>--names</c>.</summary>
        public PassedTestNames PassedNames { get; } = new();

        public int TotalPassed { get; set; }
        public int TotalFailed { get; set; }
        public int TotalSkipped { get; set; }
        public int ProjectCount { get; set; }
        public double TotalDurationMs { get; set; }

        /// <summary>
        /// Whether <see cref="TotalDurationMs"/> is known below the second. The sources that print whole units
        /// (VSTest's minimal summary) clear it; MTP's <c>duration: 1m 02s 500ms</c>, which always carries its
        /// milliseconds below a minute, and the console logger's <c>Total time: 0.4814 Seconds</c>, rounded to four
        /// decimals rather than truncated, never do.
        /// </summary>
        public bool DurationExact { get; set; } = true;

        public bool ZeroTestsFound { get; set; }

        /// <summary>The first filter expression a "No test matches" line quoted, or <see langword="null"/>.</summary>
        public string? ZeroTestsFilter { get; set; }

        /// <summary>The file names of the assemblies that matched or ran no test, distinct, in order of appearance.</summary>
        public List<string> ZeroTestsAssemblies { get; } = [];

        /// <summary>The file names of the assemblies VSTest's "Test run for" headers named, distinct, in order.</summary>
        public List<string> VsTestRunAssemblies { get; } = [];

        /// <summary>
        /// The file names of the assemblies the VSTest output named, in its headers and its summary lines, distinct.
        /// </summary>
        public List<string> VsTestAssemblies { get; } = [];

        /// <summary>Bare VSTest names read while no single header could vouch for their assembly.</summary>
        public List<string> UnattributedVsTestNames { get; } = [];

        /// <summary>Test assemblies an MTP run announced with "Running tests from".</summary>
        public int MtpAssembliesRun { get; set; }

        /// <summary>The file name of the assembly the last "Running tests from" line named, or <see langword="null"/>.</summary>
        public string? MtpAssembly { get; set; }

        /// <summary>The MTP run summary's verdict was "Zero tests ran".</summary>
        public bool MtpZeroTestsVerdict { get; set; }

        /// <summary>Whether the output holds an MTP <c>Test run summary:</c> block.</summary>
        public bool MtpRunSummarySeen { get; set; }

        /// <summary>
        /// Whether the output carries a run-level verdict that is not a pass: an MTP <c>Test run summary:</c> whose
        /// verdict is neither <c>Passed!</c> nor <c>Zero tests ran</c>, the console logger's <c>Test Run Failed.</c>
        /// or <c>Test Run Aborted.</c>, or <c>The active test run was aborted</c>.
        /// </summary>
        public bool RunVerdictNotAPass { get; set; }

        /// <summary>Console-logger "Test Run Successful."/"Test Run Failed." blocks seen.</summary>
        public int TestRunBlocks { get; set; }

        /// <summary>"The following Tests are available:" headers seen, one per project of a <c>--list-tests</c> run.</summary>
        public int ListedProjects { get; set; }

        /// <summary>The test names a <c>--list-tests</c> run listed, in listed order.</summary>
        public List<string> ListedTests { get; } = [];

        /// <summary>The counts the console logger's "Test Run" block lines gave; used only if a header was seen.</summary>
        public RunTotals ConsoleLogger { get; } = new();

        /// <summary>The terminal logger's whole-run totals, or <see langword="null"/> when it printed none.</summary>
        public RunTotals? Terminal { get; set; }
    }

    private sealed class RunTotals
    {
        public int Passed { get; set; }
        public int Failed { get; set; }
        public int Skipped { get; set; }
        public double DurationMs { get; set; }

        /// <summary>Whether <see cref="DurationMs"/> is known below the second; see <see cref="ParseState.DurationExact"/>.</summary>
        public bool DurationExact { get; set; } = true;
    }

    /// <summary>Failures that share a message and a location, in order of appearance; one entry of the block.</summary>
    /// <param name="Members">The failures, at least one.</param>
    private sealed record FailureGroup(IReadOnlyList<FailureInfo> Members);

    /// <summary>A failed test as the report shows it.</summary>
    /// <param name="TestName">The test's name.</param>
    /// <param name="Duration">How long it ran, as the runner printed it.</param>
    /// <param name="MessageLines">
    /// The trimmed, non-empty lines of its message, compacted when the report is rendered, once the number of
    /// failures shown, which sets how long each message may be, is known.
    /// </param>
    /// <param name="PresetMessage">The message to show instead, already compacted.</param>
    /// <param name="SourceRef">Where it failed, or an empty string.</param>
    /// <param name="Output">What it printed.</param>
    private sealed record FailureInfo(string TestName, string Duration, IReadOnlyList<string> MessageLines,
        string? PresetMessage, string SourceRef, IReadOnlyList<string> Output);
}
