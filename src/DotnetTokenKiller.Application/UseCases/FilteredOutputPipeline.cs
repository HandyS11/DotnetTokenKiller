using System.Diagnostics;
using System.Globalization;
using System.Text;
using DotnetTokenKiller.Application.Helpers;
using DotnetTokenKiller.Domain;
using DotnetTokenKiller.Domain.Configuration;
using DotnetTokenKiller.Domain.Execution;
using DotnetTokenKiller.Domain.Filters;
using DotnetTokenKiller.Domain.Tee;
using DotnetTokenKiller.Domain.Text;
using DotnetTokenKiller.Domain.Tracking;

namespace DotnetTokenKiller.Application.UseCases;

/// <summary>
/// Condenses captured output and records what it cost, independent of how the output was obtained.
/// </summary>
/// <remarks>
/// Shared by <see cref="FilteredRunUseCase"/> (which runs a process) and
/// <see cref="PipeFilterUseCase"/> (which reads stdin) so the raw-tail rule, the outcome ordering,
/// the glyph rules, and the tracking shape cannot drift between the two entry points.
/// </remarks>
/// <param name="tracker">The tracking store.</param>
/// <param name="output">The text writer for user-facing output.</param>
/// <param name="configProvider">The configuration provider.</param>
public sealed class FilteredOutputPipeline(
    ITracker tracker,
    TextWriter output,
    IConfigProvider configProvider)
{
    /// <summary>
    /// Loads the configuration for a run and, when tracking is enabled, starts tracking setup in the
    /// background. Call it as the run starts, before its output exists, and pass the result to
    /// <see cref="ProcessAsync(FilteredOutputRequest, ITeeSession, PreparedRun, CancellationToken)"/>.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The loaded configuration and the started warm-up.</returns>
    public async Task<PreparedRun> BeginAsync(CancellationToken cancellationToken = default)
    {
        var config = await configProvider.LoadAsync(cancellationToken).ConfigureAwait(false);
        var warmUp = config.Tracking.Enabled
            ? TrackingWarmUp.Start(tracker, config.Tracking.Tokenizer, cancellationToken)
            : TrackingWarmUp.None;

        return new PreparedRun(config, warmUp);
    }

    /// <summary>Filters the request's output, writes it, and records the run, preparing it first.</summary>
    /// <remarks>
    /// For callers with no earlier point to start setup at: the configuration load and tracking setup
    /// start here, so they overlap only this call's own filtering and output, not a child process or
    /// a stdin read.
    /// </remarks>
    /// <param name="request">The output and metadata to process.</param>
    /// <param name="session">
    /// The log opened for this run, finalized here. Callers with nothing to log pass
    /// <see cref="NullTeeSession.Instance"/>.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// The request's exit code, or <see cref="ExitCodes.NoTestsMatched"/> when the context asks to fail on an empty
    /// run and either the filter reports that no test matched or, on a zero exit, dtk could not read the output.
    /// </returns>
    public async Task<int> ProcessAsync(
        FilteredOutputRequest request,
        ITeeSession session,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(session);

        var prepared = await BeginAsync(cancellationToken).ConfigureAwait(false);
        return await ProcessAsync(request, session, prepared, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Filters the request's output, writes it, and records the run.</summary>
    /// <param name="request">The output and metadata to process.</param>
    /// <param name="session">
    /// The log opened for this run, finalized here. Callers with nothing to log pass
    /// <see cref="NullTeeSession.Instance"/>.
    /// </param>
    /// <param name="prepared">What <see cref="BeginAsync"/> returned when this run started.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// The request's exit code, or <see cref="ExitCodes.NoTestsMatched"/> when the context asks to fail on an empty
    /// run and either the filter reports that no test matched or, on a zero exit, dtk could not read the output.
    /// </returns>
    public async Task<int> ProcessAsync(
        FilteredOutputRequest request,
        ITeeSession session,
        PreparedRun prepared,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(prepared);

        var config = prepared.Config;
        var options = request.Options.Normalized();
        var stripped = AnsiStrip.Strip(request.RawOutput);

        var (result, filterFaulted) =
            await ApplyFilterSafelyAsync(request, stripped, options).ConfigureAwait(false);
        var filtered = result.Output;
        var fallback = filterFaulted || string.IsNullOrWhiteSpace(filtered);

        // The filter saw the child's exit code; the run's own code may differ when --fail-on-empty is set and no
        // test matched, or when dtk could not read the output at all (the filter threw or recognised nothing), so
        // it cannot confirm that a test ran: only the test filter's runs carry the flag, and a zero exit then fails
        // closed. The log, the record and the return value all use this one.
        var failOnEmpty = request.Context.Test.FailOnEmpty;
        var unconfirmed = failOnEmpty && fallback && request.ExitCode == 0;
        var exitCode = (failOnEmpty && result.NoTestsMatched) || unconfirmed
            ? ExitCodes.NoTestsMatched
            : request.ExitCode;

        // Finalized before the output is capped, because the footer names the log when there is one.
        var logHint = await FinalizeTeeAsync(session, exitCode, cancellationToken).ConfigureAwait(false);

        var shownLogHint = options.ShowLogHint ? logHint : null;
        // A filtered run never prints nothing, whatever the exit code, and the last line of every
        // filtered run is its single status line. A faulted filter is checked first: its raw text is
        // shown whole (not cut to a tail) and the run is FilterFaulted even when that text is empty.
        // That precedence is deliberate; ProcessAsync_PrefersFilterFaulted_WhenBothConditionsOverlap
        // covers it.
        RunOutcome outcome;
        if (filterFaulted)
        {
            filtered = BuildFallback($"dotnet {request.CommandSlug}", exitCode, stripped, tailOnly: false, unconfirmed);
            outcome = RunOutcome.FilterFaulted;
        }
        else if (fallback)
        {
            filtered = BuildFallback($"dotnet {request.CommandSlug}", exitCode, stripped, tailOnly: true, unconfirmed);
            outcome = RunOutcome.RawTailFallback;
        }
        else
        {
            outcome = RunOutcome.Filtered;
        }

        // Capped before the --tee warning and the hint go in, so neither is ever counted or cut: body, cap footer
        // (or a compact listing's pointer line), notes, --tee warning, log hint, status.
        filtered = Cap(filtered, options.MaxLines, CapFooterTarget(request, outcome, logHint),
            result.Condensed && outcome == RunOutcome.Filtered);
        foreach (var note in request.Notes)
        {
            filtered = InsertBeforeLastLine(filtered, note);
        }

        if (request.RawCopyFailure is { } rawCopyFailure)
        {
            // Shown under --quiet too: the user asked for this evidence, and it is incomplete.
            filtered = InsertBeforeLastLine(filtered,
                $"⚠ --tee: could not write {options.TeePath}: {rawCopyFailure}");
        }

        if (shownLogHint is not null)
        {
            filtered = InsertBeforeLastLine(filtered, shownLogHint);
        }

        filtered = NormalizeGlyphs(filtered, config);

        if (options.VerbosityLevel >= 2)
        {
            var elapsedMs = (long)Stopwatch.GetElapsedTime(request.StartTimestamp).TotalMilliseconds;
            await output.WriteLineAsync("[raw output]").ConfigureAwait(false);
            await output.WriteLineAsync(stripped).ConfigureAwait(false);
            await output.WriteLineAsync($"[elapsed: {elapsedMs}ms]").ConfigureAwait(false);
        }

        await output.WriteAsync(filtered).ConfigureAwait(false);

        // The record carries the run's own exit code, so it agrees with the log and the return value.
        await TrackIfEnabledAsync(prepared, request with { ExitCode = exitCode }, stripped, filtered,
                Stopwatch.GetElapsedTime(request.StartTimestamp), outcome, cancellationToken)
            .ConfigureAwait(false);

        return exitCode;
    }

    /// <summary>
    /// Caps the output with <see cref="OutputCap"/>; a compact failure listing the cap left whole still has a fuller
    /// form, so one line where the footer would be says where it is. A cut listing's footer already does, and
    /// neither line counts against the cap.
    /// </summary>
    /// <param name="text">The output; its last line is the status line.</param>
    /// <param name="maxLines">The cap; zero or less turns it off.</param>
    /// <param name="footerTarget">What the footer or the pointer line names, from <see cref="CapFooterTarget"/>.</param>
    /// <param name="condensed">Whether the filter returned its compact failure listing.</param>
    /// <returns>The capped text, or the whole text with the pointer line before its status line.</returns>
    private static string Cap(string text, int maxLines, string footerTarget, bool condensed)
    {
        // Only a cap makes a listing compact; without one there is no fuller form to point to.
        if (!condensed || maxLines <= 0 || OutputCap.BodyLineCount(text) > maxLines)
        {
            return OutputCap.Truncate(text, maxLines, footerTarget);
        }

        return InsertBeforeLastLine(text, $"… one line per failure ({footerTarget})");
    }

    /// <summary>
    /// What the cap's footer, or a compact listing's pointer line, points to: <c>dtk log &lt;slug&gt; --filtered</c>,
    /// with the run's <c>--names</c> and <c>--show-output</c>, when the cut text can be printed again from the saved
    /// log; plain <c>dtk log</c> when only the raw output is useful (a fallback or faulted filter, or a filter that
    /// needs more than its text); and a rerun when no log was kept or the text already is a saved log's, whatever
    /// log the re-read selected.
    /// </summary>
    /// <param name="request">The run; its slug names the log and <see cref="FilteredOutputRequest.FromSavedLog"/> says the text came from one.</param>
    /// <param name="outcome">How the output was produced.</param>
    /// <param name="logHint">The hint of the log kept for this run, or <see langword="null"/> when none was.</param>
    /// <returns>The text between the footer's parentheses.</returns>
    private static string CapFooterTarget(FilteredOutputRequest request, RunOutcome outcome, string? logHint)
    {
        if (logHint is null || request.FromSavedLog)
        {
            return "rerun without --max-lines";
        }

        if (outcome != RunOutcome.Filtered || DotnetSubcommands.NotRefilterableFromLog.Contains(request.CommandSlug))
        {
            return "dtk log";
        }

        // The options that add lines to a test run's output; a re-read without them would not print those lines.
        var test = request.Context.Test;
        var names = test.Names ? " --names" : string.Empty;
        var showOutput = test.ShowOutput ? " --show-output" : string.Empty;
        return request.CommandSlug == DotnetSubcommands.Test
            ? $"dtk log {request.CommandSlug} --filtered{names}{showOutput}"
            : $"dtk log {request.CommandSlug} --filtered";
    }

    /// <summary>
    /// Ends a run whose <c>--tee</c> copy cannot be created before it starts: writes the run's only line, naming
    /// the path and the reason, with the glyph rules every filtered run's output follows, and returns the exit
    /// code the run must end with.
    /// </summary>
    /// <param name="exception">Why the copy cannot be created; its message is <c>&lt;path&gt;: &lt;reason&gt;</c>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see cref="ExitCodes.UsageError"/>.</returns>
    internal async Task<int> RefuseRawCopyAsync(
        RawOutputCopyException exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(exception);

        var config = await configProvider.LoadAsync(cancellationToken).ConfigureAwait(false);
        var line = NormalizeGlyphs($"✗ dtk: --tee cannot create {exception.Message}", config);
        await output.WriteLineAsync(line).ConfigureAwait(false);
        return ExitCodes.UsageError;
    }

    /// <summary>Applies the filter, falling back to raw output if the filter throws (never breaks the workflow).</summary>
    /// <param name="request">The request whose filter, exit code and context are used.</param>
    /// <param name="stripped">The ANSI-stripped command output.</param>
    /// <param name="options">The normalized output options: verbosity for diagnostics, and the line cap the filter is told.</param>
    /// <returns>
    /// The filtered output and whether the filter threw. A faulted filter yields the stripped
    /// output unchanged.
    /// </returns>
    private async Task<(FilterResult Result, bool Faulted)> ApplyFilterSafelyAsync(
        FilteredOutputRequest request,
        string stripped,
        OutputOptions options)
    {
        var verbosityLevel = options.VerbosityLevel;
        try
        {
            var result = request.Filter is IContextualOutputFilter contextual
                ? contextual.Apply(stripped, request.ExitCode, request.Context with { MaxLines = options.MaxLines })
                : new FilterResult(request.Filter.Apply(stripped, request.ExitCode));
            return (result, false);
        }
        catch
        {
            // Intentional: filter errors must not break the user's workflow
            if (verbosityLevel >= 2)
            {
                await output.WriteLineAsync("[filter error — using raw output]").ConfigureAwait(false);
            }

            return (new FilterResult(stripped), true);
        }
    }

    /// <summary>Replaces ✓/✗/⚠ glyphs with ASCII equivalents when emoji are disabled or NO_COLOR is set.</summary>
    /// <param name="filtered">The filtered output text.</param>
    /// <param name="config">The DTK configuration.</param>
    /// <returns>The output with glyphs normalized according to configuration and environment.</returns>
    private static string NormalizeGlyphs(string filtered, DtkConfig config)
    {
        if (config.Display.Emoji && Environment.GetEnvironmentVariable("NO_COLOR") is null)
        {
            return filtered;
        }

        return filtered
            .Replace("✓", "ok:", StringComparison.Ordinal)
            .Replace("✗", "FAIL:", StringComparison.Ordinal)
            .Replace("⚠", "WARN:", StringComparison.Ordinal);
    }

    /// <summary>
    /// Builds the fallback shown when the filter left nothing to show or threw: the raw output (whole, or its
    /// <see cref="RawTail"/>), then the run's single status line.
    /// </summary>
    /// <param name="command">The command name the fallback status line shows (<c>dotnet</c> and the subcommand).</param>
    /// <param name="exitCode">The process exit code; non-zero selects the failure status line.</param>
    /// <param name="rawOutput">The raw (ANSI-stripped) command output.</param>
    /// <param name="tailOnly">Whether to show only the <see cref="RawTail"/> of <paramref name="rawOutput"/>.</param>
    /// <param name="unconfirmed">
    /// Whether <c>--fail-on-empty</c> failed this zero-exit run because it could not confirm from the output that a
    /// test ran.
    /// </param>
    private static string BuildFallback(
        string command,
        int exitCode,
        string rawOutput,
        bool tailOnly,
        bool unconfirmed)
    {
        var sb = new StringBuilder();
        var hasOutput = !string.IsNullOrWhiteSpace(rawOutput);
        if (hasOutput && tailOnly)
        {
            sb.Append(RawTail.Last(rawOutput));
        }
        else if (hasOutput)
        {
            sb.Append(rawOutput);
            if (!rawOutput.EndsWith('\n'))
            {
                sb.Append('\n');
            }
        }

        return sb.Append(FallbackStatusLine(command, exitCode, hasOutput, unconfirmed)).Append('\n').ToString();
    }

    private static string FallbackStatusLine(string command, int exitCode, bool hasOutput, bool unconfirmed)
    {
        if (unconfirmed)
        {
            var cause = hasOutput ? "output not recognized" : "no output";
            return $"✗ {command}: {cause} — --fail-on-empty could not confirm a test ran";
        }

        if (exitCode != 0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"✗ {command} failed (exit {exitCode})");
        }

        return hasOutput
            ? $"⚠ {command}: output not recognized, raw tail shown above"
            : $"✓ {command} (no output)";
    }

    /// <summary>Inserts a line before the last line of a text, so a trailing status line stays last.</summary>
    /// <param name="text">The text whose last line, with its terminating newline if any, moves down.</param>
    /// <param name="line">The line to insert, without a terminator.</param>
    private static string InsertBeforeLastLine(string text, string line)
    {
        var body = text.EndsWith('\n') ? text.AsSpan(0, text.Length - 1) : text.AsSpan();
        var lastLineStart = body.LastIndexOf('\n') + 1;

        return $"{text.AsSpan(0, lastLineStart)}{line}\n{text.AsSpan(lastLineStart)}";
    }

    /// <summary>Finalizes a tee session, swallowing any failure so a broken log cannot fail the run.</summary>
    /// <param name="session">The session to finalize.</param>
    /// <param name="exitCode">The exit code to record in the log.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The log hint, or <see langword="null"/> when no log was kept or finalizing failed.</returns>
    internal static async Task<string?> FinalizeTeeAsync(
        ITeeSession session,
        int exitCode,
        CancellationToken cancellationToken)
    {
        try
        {
            return await session.FinalizeAsync(exitCode, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Intentional: tee errors must not surface to the user
            return null;
        }
    }

    /// <summary>
    /// What the reader would have received without dtk: under a cap the last lines of the raw output, otherwise the
    /// raw output; either way at most the reader limit, and never more than the raw tokens.
    /// </summary>
    /// <param name="maxLines">The run's <c>--max-lines</c>, zero or less when uncapped.</param>
    /// <param name="stripped">The ANSI-stripped raw output.</param>
    /// <param name="inputTokens">The tokens in the raw output.</param>
    /// <param name="tokenizer">The tokenizer to estimate with.</param>
    /// <returns>The baseline in tokens.</returns>
    private static int BaselineFor(int maxLines, string stripped, int inputTokens, TokenizerModel tokenizer)
    {
        if (maxLines <= 0)
        {
            return ReadBaseline.Uncapped(inputTokens);
        }

        return stripped.Length == 0
            ? 0
            : Math.Min(ReadBaseline.Uncapped(inputTokens),
                TokenEstimator.Estimate(RawTail.LastLines(stripped, maxLines), tokenizer));
    }

    private async Task TrackIfEnabledAsync(
        PreparedRun prepared,
        FilteredOutputRequest request,
        string stripped,
        string filtered,
        TimeSpan elapsed,
        RunOutcome outcome,
        CancellationToken cancellationToken)
    {
        var config = prepared.Config;
        if (!config.Tracking.Enabled)
        {
            return;
        }

        try
        {
            // Setup started in BeginAsync has usually finished while the child ran or stdin was
            // read. This never throws; a failed setup resurfaces in Estimate or RecordAsync below,
            // inside this catch.
            await prepared.WarmUp.WhenReadyAsync().ConfigureAwait(false);

            var inputTokens = request.InputTokenCounter is { } counter
                ? await counter.TotalAsync().ConfigureAwait(false)
                : TokenEstimator.Estimate(stripped, config.Tracking.Tokenizer);
            var outputTokens = TokenEstimator.Estimate(filtered, config.Tracking.Tokenizer);
            // Clamped: a filter whose own status line outweighs its input saved nothing, and a negative
            // saving would be read as a loss. OutputTokens still records what the caller actually saw.
            var savedTokens = Math.Max(0, inputTokens - outputTokens);
            var savingsPct = inputTokens > 0 ? (double)savedTokens / inputTokens * 100.0 : 0.0;

            var record = new CommandRecord(
                DateTimeOffset.UtcNow,
                request.CommandSlug,
                Environment.CurrentDirectory,
                new TokenStatistics(inputTokens, outputTokens, savedTokens, savingsPct),
                elapsed)
            {
                Success = request.ExitCode == 0,
                Outcome = outcome,
                Source = request.Source,
                BaselineTokens = BaselineFor(request.Options.MaxLines, stripped, inputTokens, config.Tracking.Tokenizer)
            };

            await tracker.RecordAsync(record, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Intentional: tracking errors must not surface to the user
        }
    }
}
