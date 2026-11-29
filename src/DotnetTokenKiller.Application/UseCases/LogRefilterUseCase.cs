using System.Diagnostics;
using DotnetTokenKiller.Domain.Filters;
using DotnetTokenKiller.Domain.Tee;
using DotnetTokenKiller.Domain.Tracking;

namespace DotnetTokenKiller.Application.UseCases;

/// <summary>Filters a saved tee log again, with the exit code its header recorded.</summary>
/// <param name="pipeline">The shared output-filtering pipeline.</param>
public sealed class LogRefilterUseCase(FilteredOutputPipeline pipeline)
{
    private const string TruncationNote = "⚠ log truncated at its byte cap: filtered as far as it goes";

    /// <summary>Runs the saved body through <paramref name="filter"/> and writes the result; no new log is written.</summary>
    /// <param name="filter">The filter of the saved run's subcommand.</param>
    /// <param name="command">The subcommand and arguments parsed from the log's header.</param>
    /// <param name="view">The log to filter; its header must carry an exit code.</param>
    /// <param name="options">Display flags.</param>
    /// <param name="test">Test display options handed to the filter.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Always 0: the command reports the saved run's verdict in its status line, not its exit code.</returns>
    /// <exception cref="ArgumentException">The log has no header, or its header has no exit code.</exception>
    public async Task<int> RunAsync(
        IOutputFilter filter,
        SavedCommand command,
        LogView view,
        OutputOptions options,
        TestOptions test,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(test);

        if (view.Entry.Header is not { ExitCode: { } exitCode } header)
        {
            throw new ArgumentException("The log has no recorded exit code.", nameof(view));
        }

        var startTimestamp = Stopwatch.GetTimestamp();
        var (body, truncated) = DropTruncationMarker(view.Body);
        var request = new FilteredOutputRequest(
            filter,
            body + "\n",
            exitCode,
            command.Slug,
            header.CommandLine,
            RunSource.Pipe,
            options,
            startTimestamp)
        {
            FromSavedLog = true,
            Notes = truncated ? [TruncationNote] : [],
            Context = new FilterContext
            {
                Source = RunSource.Pipe,
                Arguments = command.Arguments,
                WorkingDirectory = header.ProjectPath,
                Test = test,
                ExitCodeGiven = !(header.Source == RunSource.Pipe && exitCode == 0)
            }
        };

        await pipeline.ProcessAsync(request, NullTeeSession.Instance, cancellationToken).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Removes a body's last line when it is the tee truncation marker.</summary>
    /// <param name="body">The log body, without a trailing line feed.</param>
    private static (string Body, bool Truncated) DropTruncationMarker(string body)
    {
        var trimmed = body.TrimEnd('\n');
        var lastBreak = trimmed.LastIndexOf('\n');
        var lastLine = lastBreak < 0 ? trimmed : trimmed[(lastBreak + 1)..];
        if (!TeeTruncationMarker.IsMarkerLine(lastLine))
        {
            return (body, false);
        }

        return (lastBreak < 0 ? string.Empty : trimmed[..lastBreak], true);
    }
}
