using DotnetTokenKiller.Application.Helpers;
using DotnetTokenKiller.Domain.Filters;
using DotnetTokenKiller.Domain.Tracking;

namespace DotnetTokenKiller.Application.UseCases;

/// <summary>Everything <see cref="FilteredOutputPipeline"/> needs to condense one batch of output.</summary>
/// <param name="Filter">The output filter to apply.</param>
/// <param name="RawOutput">The raw, un-stripped output to condense.</param>
/// <param name="ExitCode">The producing command's exit code; the sole source of the success verdict.</param>
/// <param name="CommandSlug">The canonical name this run is tracked and tee'd under.</param>
/// <param name="DisplayCommandLine">The command line as the caller spelled it. No filter or pipeline step reads it now (the fallback status line names only the subcommand); it stays for the request's shape.</param>
/// <param name="Source">Where the raw output came from.</param>
/// <param name="Options">
/// Display flags. The pipeline calls <see cref="OutputOptions.Normalized"/> on this defensively, so
/// callers do not need to pre-normalize.
/// </param>
/// <param name="StartTimestamp">
/// A <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/> value taken by the caller. The caller
/// owns it because the run path must include the child process's time while the pipe path must not.
/// </param>
/// <remarks>
/// A parameter object rather than positional parameters: the eight values exceed the seven-parameter
/// limit S107 enforces, and the build treats analyzer warnings as errors.
/// </remarks>
public sealed record FilteredOutputRequest(
    IOutputFilter Filter,
    string RawOutput,
    int ExitCode,
    string CommandSlug,
    string DisplayCommandLine,
    RunSource Source,
    OutputOptions Options,
    long StartTimestamp)
{
    /// <summary>
    /// The counter that was fed the raw stdout as it streamed and finished with the stderr text, or
    /// <see langword="null"/> to count <see cref="RawOutput"/> when tracking. When present, its total
    /// is the count of the stripped <see cref="RawOutput"/>, computed mostly while the child ran.
    /// </summary>
    public ChunkedTokenCounter? InputTokenCounter { get; init; }

    /// <summary>What a contextual filter may know about the run.</summary>
    public FilterContext Context { get; init; } = FilterContext.Unknown;

    /// <summary>
    /// Why the <c>--tee</c> copy of the raw output (<see cref="OutputOptions.TeePath"/>) could not be fully
    /// written, or <see langword="null"/> when it was, or none was asked for. Reported in one line before the
    /// status line; it never changes the exit code or the filtered output.
    /// </summary>
    public string? RawCopyFailure { get; init; }

    /// <summary>
    /// Whether <see cref="RawOutput"/> is a saved tee log's body being filtered again, not output dtk just
    /// received.
    /// </summary>
    public bool FromSavedLog { get; init; }

    /// <summary>
    /// Lines written one per line after the output is capped and before the <c>--tee</c> warning, the log hint
    /// and the status line. They are never counted or cut.
    /// </summary>
    public IReadOnlyList<string> Notes { get; init; } = [];
}
