using System.Globalization;
using DotnetTokenKiller.Domain.Tracking;
using Spectre.Console;

namespace DotnetTokenKiller.Cli.Formatting;

/// <summary>Renders the rtk-style token-savings dashboard for <c>dtk gain</c>.</summary>
internal static class GainDashboardRenderer
{
    /// <summary>The Spectre colour every "this went well" cue shares: a gain, a high percentage, a filtered run.</summary>
    private const string GoodColor = "green";

    private const int MeterWidth = 24;
    private const int ImpactWidth = 10;
    private const int RuleWidth = 60;

    /// <summary>Writes the dashboard (header, recap, efficiency meter, per-command table).</summary>
    /// <param name="console">The console to write to.</param>
    /// <param name="summary">The summary to render; must contain at least one command.</param>
    /// <param name="scope">Human-readable scope description (e.g. "Global Scope, last 7 days").</param>
    public static void Render(IAnsiConsole console, GainSummary summary, string scope)
    {
        RenderHeader(console, scope);
        RenderRecap(console, summary);
        RenderTable(console, summary);
    }

    private static void RenderHeader(IAnsiConsole console, string scope)
    {
        console.MarkupLine($"[bold cyan]DTK Token Savings ({scope.EscapeMarkup()})[/]");
        console.MarkupLine($"[grey]{new string('═', RuleWidth)}[/]");
        console.WriteLine();
    }

    private static void RenderRecap(IAnsiConsole console, GainSummary summary)
    {
        var readPct = summary.ReadSavingsPercentage;
        var avgTime = summary.TotalCommands > 0
            ? TimeSpan.FromTicks(summary.TotalExecutionTime.Ticks / summary.TotalCommands)
            : TimeSpan.Zero;
        var saved = TokenFormat.Tokens(summary.ReadSavedTokens);
        var savedText = readPct is { } p ? $"{saved} ({Percent(p)}%)" : saved;

        console.MarkupLine($"Total commands:    {summary.TotalCommands.ToString(CultureInfo.InvariantCulture)}");
        console.MarkupLine($"dotnet printed:    {TokenFormat.Tokens(summary.TotalInputTokens)}");
        console.MarkupLine($"Read without dtk:  {TokenFormat.Tokens(summary.TotalBaselineTokens)}");
        console.MarkupLine($"Read with dtk:     {TokenFormat.Tokens(summary.TotalOutputTokens)}");
        console.MarkupLine($"[{SavedColor(summary.ReadSavedTokens)}]Tokens saved:      {savedText}[/]");
        console.MarkupLine(
            $"Typical run:       {TokenFormat.Tokens(summary.MedianInputTokens)} → {TokenFormat.Tokens(summary.MedianOutputTokens)} tokens (median)");
        console.MarkupLine(
            $"Total exec time:   {TokenFormat.Duration(summary.TotalExecutionTime)} (avg {TokenFormat.Duration(avgTime)})");

        var filled = readPct is { } r
            ? (int)Math.Clamp(Math.Round(r / 100.0 * MeterWidth), 0, MeterWidth)
            : 0;
        var figure = readPct is { } f ? $" {Percent(f)}%" : string.Empty;
        console.MarkupLine(
            $"Efficiency meter: [green]{new string('█', filled)}[/][grey]{new string('░', MeterWidth - filled)}[/]{figure}");

        if (summary.EstimatedBaselineRuns > 0)
        {
            console.MarkupLine(
                $"Read without dtk is estimated for {summary.EstimatedBaselineRuns.ToString(CultureInfo.InvariantCulture)} of {summary.TotalCommands.ToString(CultureInfo.InvariantCulture)} runs (no recorded baseline).");
        }

        console.WriteLine();
    }

    private static string Percent(double value) => value.ToString("F1", CultureInfo.InvariantCulture);

    private static void RenderTable(IAnsiConsole console, GainSummary summary)
    {
        var rows = new List<(string Command, string Label, string Color, CommandGainDetail Detail)>();
        foreach (var (cmd, detail) in summary.CommandDetails)
        {
            if (detail.SuccessDetail is { } sd)
            {
                rows.Add((cmd, $"{cmd} (ok)", GoodColor, sd));
            }

            if (detail.FailureDetail is { } fd)
            {
                rows.Add((cmd, $"{cmd} (fail)", "red", fd));
            }
        }

        var maxSaved = rows.Count > 0 ? rows.Max(r => r.Detail.ReadSavedTokens) : 0;

        console.MarkupLine("[bold]By Command[/]");

        // Zeroed outer padding offsets Saved% being two characters wider than Avg% was: rows are no wider than before.
        var table = new Table()
            .Border(TableBorder.Horizontal)
            .AddColumn(new TableColumn("Command").PadLeft(0))
            .AddColumn(new TableColumn("Runs").RightAligned())
            .AddColumn(new TableColumn("Without Tool").RightAligned())
            .AddColumn(new TableColumn("Used by Tool").RightAligned())
            .AddColumn(new TableColumn("Saved").RightAligned())
            .AddColumn(new TableColumn("Saved%").RightAligned())
            .AddColumn(new TableColumn("Impact").PadRight(0));

        string? previousCommand = null;
        foreach (var (command, label, color, d) in rows)
        {
            // Spacer between command groups so ok/fail pairs read as one block.
            if (previousCommand is not null && !string.Equals(command, previousCommand, StringComparison.Ordinal))
            {
                table.AddEmptyRow();
            }

            previousCommand = command;
            table.AddRow(
                new Markup($"[{color}]{label.EscapeMarkup()}[/]"),
                new Text(d.RunCount.ToString(CultureInfo.InvariantCulture)),
                new Text(TokenFormat.Tokens(d.TotalBaselineTokens)),
                new Text(TokenFormat.Tokens(d.TotalOutputTokens)),
                new Markup(
                    $"[{SavedColor(d.ReadSavedTokens)}]{TokenFormat.Tokens(d.ReadSavedTokens)}[/]"),
                new Markup(d.ReadSavingsPercentage is { } pct
                    ? $"[{PctColor(pct)}]{Percent(pct)}%[/]"
                    : "—"),
                new Markup(ImpactBar(d.ReadSavedTokens, maxSaved)));
        }

        console.Write(table);
    }

    /// <summary>Maps a saved-token delta to a color (switch expression: Sonar S3358 bans nested ternaries).</summary>
    /// <remarks>Internal (rather than private) so tests can assert the color-bucket thresholds directly;
    /// <see cref="Spectre.Console.Testing.TestConsole"/> strips ANSI sequences from its captured output,
    /// so threshold mutations would otherwise survive rendering-level tests undetected.</remarks>
    /// <param name="saved">The saved-token delta.</param>
    internal static string SavedColor(long saved) => saved switch
    {
        > 0 => GoodColor,
        < 0 => "red",
        _ => "grey"
    };

    /// <summary>Maps a savings percentage to a color (switch expression: Sonar S3358 bans nested ternaries).</summary>
    /// <remarks>Internal (rather than private) so tests can assert the color-bucket thresholds directly;
    /// <see cref="Spectre.Console.Testing.TestConsole"/> strips ANSI sequences from its captured output,
    /// so threshold mutations would otherwise survive rendering-level tests undetected.</remarks>
    /// <param name="pct">The savings percentage.</param>
    internal static string PctColor(double pct) => pct switch
    {
        >= 80 => GoodColor,
        >= 40 => "yellow",
        _ => "red"
    };

    private static string ImpactBar(long saved, long maxSaved)
    {
        // Positive savings always get at least one block so small rows stay visible.
        var filled = saved > 0 && maxSaved > 0
            ? (int)Math.Clamp(Math.Round((double)saved / maxSaved * ImpactWidth), 1, ImpactWidth)
            : 0;
        return $"[green]{new string('█', filled)}[/][grey]{new string('░', ImpactWidth - filled)}[/]";
    }

    /// <summary>Writes the coverage report: which commands ran unfiltered, and what that cost.</summary>
    /// <param name="console">The console to write to.</param>
    /// <param name="coverage">The coverage summary to render.</param>
    /// <param name="scope">Human-readable scope description (e.g. "Global Scope, last 7 days").</param>
    public static void RenderCoverage(IAnsiConsole console, CoverageSummary coverage, string scope)
    {
        ArgumentNullException.ThrowIfNull(console);
        ArgumentNullException.ThrowIfNull(coverage);

        console.MarkupLine($"[bold cyan]DTK Filter Coverage ({scope.EscapeMarkup()})[/]");
        console.MarkupLine($"[grey]{new string('═', RuleWidth)}[/]");
        console.WriteLine();
        console.MarkupLine($"Total runs:        {coverage.TotalRuns.ToString(CultureInfo.InvariantCulture)}");
        console.MarkupLine(
            $"[yellow]Unfiltered tokens: {TokenFormat.Tokens(coverage.TotalUnfilteredInputTokens)}[/]");
        console.WriteLine();

        var table = new Table()
            .Border(TableBorder.Rounded)
            .AddColumn("Command")
            .AddColumn("Outcome")
            .AddColumn("Source")
            .AddColumn(new TableColumn("Runs").RightAligned())
            .AddColumn(new TableColumn("Raw tokens").RightAligned());

        foreach (var entry in coverage.Entries)
        {
            var tokens = entry.Outcome == RunOutcome.PassthroughUnmeasured
                ? "[grey]not measured[/]"
                : TokenFormat.Tokens(entry.TotalInputTokens);

            table.AddRow(
                entry.Command.EscapeMarkup(),
                $"[{OutcomeColor(entry.Outcome)}]{entry.Outcome}[/]",
                entry.Source == RunSource.Pipe ? "[cyan]pipe[/]" : "[grey]run[/]",
                entry.RunCount.ToString(CultureInfo.InvariantCulture),
                tokens);
        }

        console.Write(table);
    }

    /// <summary>Maps an outcome to the colour that conveys how much attention it deserves.</summary>
    /// <param name="outcome">The outcome to colour.</param>
    private static string OutcomeColor(RunOutcome outcome) => outcome switch
    {
        RunOutcome.Filtered => GoodColor,
        RunOutcome.RawTailFallback or RunOutcome.FilterFaulted => "yellow",
        _ => "red"
    };
}
