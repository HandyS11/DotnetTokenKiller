using System.Globalization;
using DotnetTokenKiller.Application.UseCases;
using DotnetTokenKiller.Cli.Commands.Settings;
using DotnetTokenKiller.Cli.Formatting;
using DotnetTokenKiller.Cli.Infrastructure;
using DotnetTokenKiller.Domain;
using DotnetTokenKiller.Domain.Configuration;
using DotnetTokenKiller.Domain.Filters;
using DotnetTokenKiller.Domain.Tee;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;
using Spectre.Console.Cli;

namespace DotnetTokenKiller.Cli.Commands;

/// <summary>Retrieves a previous run's output from the tee directory.</summary>
/// <param name="logView">The log selection and windowing use case.</param>
/// <param name="refilter">Prints a selected log through its filter again, for <c>--filtered</c>.</param>
/// <param name="services">Resolves the filter keyed to the saved command's subcommand.</param>
/// <param name="configProvider">The configuration provider, read to explain an empty result.</param>
/// <param name="console">The Spectre.Console sink for the listing table and error messages.</param>
/// <param name="output">
/// The raw writer for the retrieved output, bypassing console width wrapping so build output is
/// reproduced as it was captured.
/// </param>
/// <param name="workingDirectory">
/// Supplies the working directory to scope to. Injected rather than read from
/// <see cref="Environment.CurrentDirectory"/> so tests need not mutate process-global state.
/// </param>
internal sealed class LogCommand(
    LogViewUseCase logView,
    LogRefilterUseCase refilter,
    IServiceProvider services,
    IConfigProvider configProvider,
    IAnsiConsole console,
    TextWriter output,
    IWorkingDirectory workingDirectory) : AsyncCommand<LogCommandSettings>
{
    /// <summary>
    /// The subcommand names <c>dtk log</c> accepts: the filtered subcommands plus the measurable
    /// passthrough verbs, alphabetised so the error message is deterministic.
    /// </summary>
    private static readonly string AvailableSubcommands = string.Join(", ",
        DotnetSubcommands.Ordered.Concat(PassthroughSubcommands.Measurable.Order(StringComparer.Ordinal)));

    /// <inheritdoc/>
    public override Task<int> ExecuteAsync(
        CommandContext context,
        LogCommandSettings settings,
        CancellationToken cancellationToken)
        => RunAsync(settings, cancellationToken);

    /// <summary>Runs the command against already-parsed settings, so it is callable from tests.</summary>
    /// <param name="settings">The parsed command settings.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>0 when something was shown, 1 on a usage error or an empty result.</returns>
    internal async Task<int> RunAsync(LogCommandSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (!IsUsageValid(settings))
        {
            return 1;
        }

        // Not enforced via CommandSettings.Validate: a failed Validate throws internally and
        // Spectre exits with -1 (255 on Linux) without ever reaching Program.cs's catch block,
        // which would make this usage error exit differently from the unknown-subcommand one below.
        if (settings.Lines < 1)
        {
            console.MarkupLine("[red]--lines must be 1 or greater.[/]");
            return 1;
        }

        if (settings.Index < 1)
        {
            console.MarkupLine("[red]--index must be 1 or greater.[/]");
            return 1;
        }

        if (!TryResolveSubcommand(settings.Subcommand, out var subcommand))
        {
            return 1;
        }

        var query = new LogQuery(
            subcommand,
            settings.All ? null : workingDirectory.Current,
            settings.Index,
            settings.Lines,
            settings.Full || settings.Filtered);

        if (settings.List)
        {
            var selection = await logView.SelectAsync(query, cancellationToken).ConfigureAwait(false);
            if (selection.Matches.Count == 0)
            {
                return await ReportEmptyAsync(selection, settings, cancellationToken).ConfigureAwait(false);
            }

            TeeLogRenderer.RenderList(console, selection, settings.All);
            return 0;
        }

        LogViewResult result;
        try
        {
            result = await logView.ViewAsync(query, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            console.MarkupLine(
                "[red]That log file is no longer available[/] — most likely rotated away since it "
                + "was listed. Use [bold]--list[/] to see what is currently there.");
            return 1;
        }

        if (result.View is null)
        {
            if (result.Selection.Matches.Count > 0)
            {
                var available = result.Selection.Matches.Count.ToString(CultureInfo.InvariantCulture);
                console.MarkupLine(
                    $"[red]No log at index {settings.Index.ToString(CultureInfo.InvariantCulture)}.[/] "
                    + $"{available} available — use [bold]--list[/] to see them.");
                return 1;
            }

            return await ReportEmptyAsync(result.Selection, settings, cancellationToken).ConfigureAwait(false);
        }

        if (settings.Filtered)
        {
            return await RefilterAsync(result.View, settings, cancellationToken).ConfigureAwait(false);
        }

        await TeeLogRenderer.RenderViewAsync(output, result.View, cancellationToken).ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// Checks the options that only make sense together, in the order the usage errors are documented,
    /// reporting the first violation itself.
    /// </summary>
    /// <param name="settings">The parsed command settings.</param>
    /// <returns><see langword="false"/> when a usage error was reported.</returns>
    private bool IsUsageValid(LogCommandSettings settings)
    {
        string? alone = null;
        if (settings.MaxLines != 0)
        {
            alone = "--max-lines";
        }
        else if (settings.Names)
        {
            alone = "--names";
        }
        else if (settings.ShowOutput)
        {
            alone = "--show-output";
        }

        if (!settings.Filtered)
        {
            if (alone is null)
            {
                return true;
            }

            console.MarkupLine($"[red]dtk:[/] {alone} applies only with --filtered");
            return false;
        }

        var rawOnly = RawViewOption(settings);
        if (rawOnly is not null)
        {
            console.MarkupLine($"[red]dtk:[/] --filtered cannot be combined with {rawOnly}");
            return false;
        }

        if (settings.MaxLines < 0)
        {
            console.MarkupLine("[red]--max-lines must be 0 or more.[/]");
            return false;
        }

        return true;
    }

    /// <summary>Names the first option of the raw view that <c>--filtered</c> cannot be combined with.</summary>
    /// <param name="settings">The parsed command settings.</param>
    /// <returns>The option, or <see langword="null"/> when none is set; <c>--lines 100</c> is the default.</returns>
    private static string? RawViewOption(LogCommandSettings settings)
    {
        if (settings.List)
        {
            return "--list";
        }

        if (settings.Full)
        {
            return "--full";
        }

        return settings.Lines != 100 ? "--lines" : null;
    }

    /// <summary>Prints the selected log through the filter its own command line names.</summary>
    /// <param name="view">The selected log, whole.</param>
    /// <param name="settings">The parsed command settings.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>0 once printed, 1 on a usage error.</returns>
    private Task<int> RefilterAsync(
        LogView view,
        LogCommandSettings settings,
        CancellationToken cancellationToken)
    {
        if (view.Entry.Header is not { } header)
        {
            console.MarkupLine(
                "[red]That log has no header[/] — --filtered needs the command and exit code it records. "
                + "Use [bold]dtk log --full[/].");
            return Task.FromResult(1);
        }

        if (header.ExitCode is null)
        {
            console.MarkupLine(
                "[red]That run did not finish, or is still running[/] — no exit code was saved. "
                + "Use [bold]dtk log[/] for its output.");
            return Task.FromResult(1);
        }

        // The filter comes from the slug the log was filed under, which dtk log <subcommand> matches entries by; the
        // command line, which cannot be split again where a target held a space, gives only the arguments.
        IOutputFilter? filter = null;
        var saved = default(SavedCommand);
        if (FilteredSubcommandOf(view.Entry) is { } slug)
        {
            filter = services.GetKeyedService<IOutputFilter>(slug);
            var arguments = SavedCommandLine.TryParse(header.CommandLine, out var parsed) && parsed.Slug == slug
                ? parsed.Arguments
                : [];
            saved = new SavedCommand(slug, arguments);
        }

        if (filter is null)
        {
            console.MarkupLine(
                $"[red]No filter for:[/] {header.CommandLine.EscapeMarkup()}. "
                + "Use [bold]dtk log[/] for its output.");
            return Task.FromResult(1);
        }

        if ((settings.Names || settings.ShowOutput) && saved.Slug != DotnetSubcommands.Test)
        {
            var option = settings.Names ? "--names" : "--show-output";
            console.MarkupLine($"[red]dtk:[/] {option} applies only to dtk log test --filtered");
            return Task.FromResult(1);
        }

        return refilter.RunAsync(
            filter,
            saved,
            view,
            new OutputOptions(MaxLines: settings.MaxLines),
            new TestOptions(settings.Names, settings.ShowOutput),
            cancellationToken);
    }

    /// <summary>The filtered subcommand whose slug a log was filed under, the way its file name spells it.</summary>
    /// <param name="entry">The selected log.</param>
    /// <returns>The subcommand's canonical name, e.g. <c>list package</c>, or <see langword="null"/> for none.</returns>
    private static string? FilteredSubcommandOf(TeeLogEntry entry)
    {
        var slug = TeeLogFileName.Sanitize(entry.Slug);
        return DotnetSubcommands.Ordered.FirstOrDefault(name =>
            string.Equals(TeeLogFileName.Sanitize(name), slug, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Resolves the positional subcommand argument to the slug its tee logs were filed under,
    /// reporting the unknown-subcommand usage error itself so the caller only has to bail out.
    /// </summary>
    /// <param name="args">The raw positional arguments; empty means "every subcommand".</param>
    /// <param name="subcommand">
    /// The resolved slug, or <see langword="null"/> when <paramref name="args"/> is empty and the
    /// query should therefore not be narrowed to one subcommand.
    /// </param>
    /// <returns><see langword="false"/> when the arguments name something dtk keeps no logs for.</returns>
    private bool TryResolveSubcommand(string[] args, out string? subcommand)
    {
        subcommand = null;
        if (args.Length == 0)
        {
            return true;
        }

        if (DotnetSubcommands.TryMatch(args, out var match))
        {
            subcommand = match.Name;
            return true;
        }

        if (PassthroughSubcommands.IsMeasurable(args))
        {
            // Measurable passthrough runs (publish, ef migrations, ...) are tee'd exactly like a
            // filtered run, under the slug PassthroughSubcommands.CommandName produces — the same
            // computation production uses to name the file in the first place.
            subcommand = PassthroughSubcommands.CommandName(args);
            return true;
        }

        console.MarkupLine($"[red]No logs are kept for:[/] {string.Join(' ', args).EscapeMarkup()}.");
        console.MarkupLine($"Available: {AvailableSubcommands.EscapeMarkup()}");
        return false;
    }

    /// <summary>
    /// Explains why nothing was found. The reason matters more than the fact: a bare "not found"
    /// reads as a broken feature rather than as configuration (tee off, or which runs are kept) or
    /// scope (logs filed under another project).
    /// </summary>
    /// <param name="selection">The empty selection, carrying the excluded-legacy count.</param>
    /// <param name="settings">The parsed settings, for tailoring the message.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Always 1.</returns>
    private async Task<int> ReportEmptyAsync(
        LogSelection selection,
        LogCommandSettings settings,
        CancellationToken cancellationToken)
    {
        var config = await configProvider.LoadAsync(cancellationToken).ConfigureAwait(false);
        var scope = settings.All ? "no logs found" : "no logs for this project";
        console.MarkupLine($"[yellow]{scope}.[/]");

        if (config.Tee.Mode == TeeMode.Never)
        {
            console.MarkupLine(
                "Tee is disabled ([bold]tee.mode[/] = [bold]Never[/]). "
                + "Enable it with [bold]dtk config set tee.mode Failures[/].");
        }
        else if (config.Tee.Mode == TeeMode.Failures)
        {
            console.MarkupLine(
                "[bold]tee.mode[/] is [bold]Failures[/]: the latest run of each kind is saved, and "
                + "older runs only when they failed with 500 bytes of output or more. Use "
                + "[bold]dtk config set tee.mode Always[/] to keep older passing runs too.");
        }
        else
        {
            console.MarkupLine(
                "The latest run of each kind is saved, and older runs only with 500 bytes of output "
                + "or more.");
        }

        if (selection.LegacyExcluded > 0)
        {
            var count = selection.LegacyExcluded.ToString(CultureInfo.InvariantCulture);
            console.MarkupLine(
                $"{count} older log(s) predate project tracking — see [bold]--all[/].");
        }

        if (!settings.All && selection.LegacyExcluded == 0)
        {
            console.MarkupLine("Logs from other projects may exist — see [bold]--all[/].");
        }

        return 1;
    }
}
