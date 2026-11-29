using System.ComponentModel;
using Spectre.Console.Cli;

namespace DotnetTokenKiller.Cli.Commands.Settings;

/// <summary>Settings for the <c>log</c> command.</summary>
/// <remarks>
/// Deliberately not derived from <see cref="OutputDisplaySettings"/>: those flags describe how a
/// filtered run presents itself, and most of them do not apply to retrieving output from disk. Three
/// of them do under <c>--filtered</c> (<c>--max-lines</c>, <c>--names</c>, <c>--show-output</c>), and
/// are declared here again, validated in <c>LogCommand.RunAsync</c> like the rest.
/// Deliberately has no <see cref="CommandSettings.Validate"/> override, either: Spectre catches the
/// <c>CommandRuntimeException</c> a failed <c>Validate</c> throws internally and exits with -1 (255
/// on Linux), bypassing <c>Program.cs</c>'s catch block entirely — which would make a
/// <c>--lines</c>/<c>--index</c> usage error exit with a different code than the unknown-subcommand
/// usage error <c>LogCommand.RunAsync</c> already reports as 1. Both range checks are validated
/// there instead, alongside that check, so every usage error in this command exits the same way.
/// </remarks>
internal sealed class LogCommandSettings : CommandSettings
{
    /// <summary>Gets the dotnet subcommand tokens to restrict the search to.</summary>
    [CommandArgument(0, "[subcommand]")]
    [Description("Only show logs for this dotnet subcommand, e.g. build or list package")]
    public string[] Subcommand { get; init; } = [];

    /// <summary>Gets a value indicating whether to list matching logs instead of showing one.</summary>
    [CommandOption("--list")]
    [Description("List the available logs instead of printing one")]
    public bool List { get; init; }

    /// <summary>Gets which of the matches to show, 1-based and newest first.</summary>
    [CommandOption("--index")]
    [Description("Which of the matching logs to show, newest first (default 1)")]
    [DefaultValue(1)]
    public int Index { get; init; } = 1;

    /// <summary>Gets how many trailing lines to print.</summary>
    [CommandOption("--lines")]
    [Description("How many trailing lines to print (default 100)")]
    [DefaultValue(100)]
    public int Lines { get; init; } = 100;

    /// <summary>Gets a value indicating whether to print the whole log.</summary>
    [CommandOption("--full")]
    [Description("Print the whole log instead of a trailing window")]
    public bool Full { get; init; }

    /// <summary>Gets a value indicating whether to include logs from other projects.</summary>
    [CommandOption("--all")]
    [Description("Include logs from every project, not just this directory")]
    public bool All { get; init; }

    /// <summary>Gets a value indicating whether to print the saved run through its filter again.</summary>
    [CommandOption("--filtered")]
    [Description("Print the saved run through its filter again, with the exit code it recorded")]
    public bool Filtered { get; init; }

    /// <summary>Gets the most lines of filtered output to print under <c>--filtered</c>, or 0 for no limit.</summary>
    [CommandOption("--max-lines <N>")]
    [Description("With --filtered: print at most N lines of filtered output (0: no limit)")]
    [DefaultValue(0)]
    public int MaxLines { get; init; }

    /// <summary>Gets a value indicating whether <c>--filtered</c> lists the passed tests too.</summary>
    [CommandOption("--names")]
    [Description("With --filtered, for a test log: list the tests that passed")]
    public bool Names { get; init; }

    /// <summary>Gets a value indicating whether <c>--filtered</c> shows a failing test's console output.</summary>
    [CommandOption("--show-output")]
    [Description("With --filtered, for a test log: show each failing test's console output")]
    public bool ShowOutput { get; init; }
}
