using System.Diagnostics;
using System.Text;
using DotnetTokenKiller.Application.Helpers;
using DotnetTokenKiller.Domain.Filters;
using DotnetTokenKiller.Domain.Tee;
using DotnetTokenKiller.Domain.Tracking;

namespace DotnetTokenKiller.Application.UseCases;

/// <summary>Filters output that arrived on stdin rather than from a process dtk launched.</summary>
/// <param name="pipeline">The shared output-filtering pipeline.</param>
/// <param name="teeService">Opens the log the run's output is copied into.</param>
/// <param name="rawOutputCopyFactory">Creates the file <c>--tee &lt;path&gt;</c> copies the piped output into.</param>
/// <param name="input">The text reader supplying the piped output.</param>
public sealed class PipeFilterUseCase(
    FilteredOutputPipeline pipeline,
    ITeeService teeService,
    IRawOutputCopyFactory rawOutputCopyFactory,
    TextReader input)
{
    /// <summary>Reads stdin to the end, filters it, and records the run.</summary>
    /// <param name="filter">The output filter to apply.</param>
    /// <param name="commandSlug">The canonical subcommand name the output came from.</param>
    /// <param name="exitCode">
    /// The exit code of the command that produced the output. A shell pipe cannot supply this, so
    /// the caller passes it explicitly; <see langword="null"/> when it was not given, in which case the filter
    /// receives 0 and <see cref="FilterContext.ExitCodeGiven"/> is <see langword="false"/>.
    /// </param>
    /// <param name="options">Display flags.</param>
    /// <param name="test">Test display options handed to the filter; none when <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// <paramref name="exitCode"/> (0 when it was not given), so a CI step wrapping a failed build still fails.
    /// </returns>
    public async Task<int> RunAsync(
        IOutputFilter filter,
        string commandSlug,
        int? exitCode,
        OutputOptions options,
        TestOptions? test = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentException.ThrowIfNullOrWhiteSpace(commandSlug);
        ArgumentNullException.ThrowIfNull(options);

        // First, before stdin is read: a --tee path that cannot be created stops the run here, so an agent never
        // believes evidence was saved when it was not.
        IRawOutputCopy? rawCopy;
        try
        {
            rawCopy = options.TeePath is { } teePath ? rawOutputCopyFactory.Open(teePath) : null;
        }
        catch (RawOutputCopyException ex)
        {
            return await pipeline.RefuseRawCopyAsync(ex, cancellationToken).ConfigureAwait(false);
        }

        // Closed once the input is written (below), so a failure closing it is reported with the run; this
        // closes it on every other way out.
#pragma warning disable CA2007 // await using disposal does not support ConfigureAwait
        await using var copy = rawCopy;
#pragma warning restore CA2007

        var startTimestamp = Stopwatch.GetTimestamp();

        // Before reading stdin, so setup overlaps a slow producer on the other end of the pipe.
        var prepared = await pipeline.BeginAsync(cancellationToken).ConfigureAwait(false);
        var counter = prepared.Config.Tracking.Enabled
            ? new ChunkedTokenCounter(prepared.Config.Tracking.Tokenizer)
            : null;
        var raw = await ReadAllAsync(input, counter, cancellationToken).ConfigureAwait(false);
        counter?.Finish(string.Empty);

        // None from here on, as in a wrapped run once its child exits: the input is complete, and a cancellation
        // landing now must not drop the filtered output, the log or the record of a run that is already over.
        var completion = CancellationToken.None;

        // Piped input is read to completion before anything can be written, so this path gains no
        // durability. It uses the session API so the header format and the retention rules have a
        // single implementation rather than two that can drift.
        var displayCommandLine = $"dotnet {commandSlug}";
        var provisional = new TeeLogHeader(
            displayCommandLine,
            Environment.CurrentDirectory,
            null,
            RunSource.Pipe,
            DateTimeOffset.UtcNow);

#pragma warning disable CA2007 // await using disposal does not support ConfigureAwait
        await using var session = CopyingTeeSession.Wrap(
            await teeService.BeginAsync(commandSlug, provisional, completion).ConfigureAwait(false), copy);
#pragma warning restore CA2007
        await session.Writer.WriteLineAsync(raw.AsMemory(), completion).ConfigureAwait(false);
        if (copy is not null)
        {
            await copy.DisposeAsync().ConfigureAwait(false);
        }

        var request = new FilteredOutputRequest(
            filter,
            raw,
            exitCode ?? 0,
            commandSlug,
            displayCommandLine,
            RunSource.Pipe,
            options.Normalized(),
            startTimestamp)
        {
            InputTokenCounter = counter,
            RawCopyFailure = copy?.Failure,
            Context = new FilterContext
            {
                Source = RunSource.Pipe,
                WorkingDirectory = Environment.CurrentDirectory,
                Test = test ?? TestOptions.None,
                ExitCodeGiven = exitCode.HasValue
            }
        };

        return await pipeline.ProcessAsync(request, session, prepared, completion).ConfigureAwait(false);
    }

    private const int ReadBlockChars = 64 * 1024;

    /// <summary>Reads stdin to the end in blocks, feeding each to the counter as it arrives.</summary>
    /// <param name="input">The text reader supplying the piped output.</param>
    /// <param name="counter">The run's counter, or <see langword="null"/> when tracking is disabled.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    private static async Task<string> ReadAllAsync(TextReader input, ChunkedTokenCounter? counter, CancellationToken cancellationToken)
    {
        var buffer = new char[ReadBlockChars];
        var raw = new StringBuilder();
        int read;
        while ((read = await input.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
        {
            raw.Append(buffer, 0, read);
            counter?.Append(buffer.AsSpan(0, read));
        }

        return raw.ToString();
    }
}
