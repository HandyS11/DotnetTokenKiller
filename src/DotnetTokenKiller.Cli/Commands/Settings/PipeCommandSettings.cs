using System.ComponentModel;
using System.Globalization;
using DotnetTokenKiller.Domain.Filters;
using Spectre.Console.Cli;

namespace DotnetTokenKiller.Cli.Commands.Settings;

/// <summary>Settings for the <c>pipe</c> command.</summary>
internal sealed class PipeCommandSettings : OutputDisplaySettings
{
    /// <summary>Gets the dotnet subcommand tokens naming the filter to apply.</summary>
    [CommandArgument(0, "<subcommand>")]
    [Description("The dotnet subcommand whose filter to apply, e.g. build or list package")]
    public string[] Subcommand { get; init; } = [];

    /// <summary>Gets the exit code of the command that produced the piped output.</summary>
    /// <remarks>
    /// A shell pipe cannot give dtk the producing command's status. Read as text so that an absent option is
    /// <see langword="null"/>, not a known 0: filters then get 0 but are told it was not given
    /// (<see cref="FilterContext.ExitCodeGiven"/>). Pass it explicitly for an accurate verdict.
    /// </remarks>
    [CommandOption("--exit-code <CODE>")]
    [Description("Exit code of the command that produced the output")]
    public string? ExitCode { get; init; }

    /// <summary>Reads <see cref="ExitCode"/> as a number.</summary>
    /// <param name="exitCode"><see langword="null"/> when the option is absent, else the number.</param>
    /// <returns><see langword="false"/> when the option was given but is not an integer.</returns>
    public bool TryGetExitCode(out int? exitCode)
    {
        exitCode = null;
        if (ExitCode is null)
        {
            return true;
        }

        if (!int.TryParse(ExitCode, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return false;
        }

        exitCode = parsed;
        return true;
    }

    /// <summary>Gets a value indicating whether to list the test names.</summary>
    [CommandOption("--names")]
    [Description("List the names of the tests that ran (pipe test only)")]
    public bool Names { get; init; }

    /// <summary>Gets a value indicating whether to show the tests' own console output.</summary>
    [CommandOption("--show-output")]
    [Description("Show the console output the tests wrote (pipe test only)")]
    public bool ShowOutput { get; init; }

    /// <summary>Gets a value indicating whether a run in which no test matched fails.</summary>
    [CommandOption("--fail-on-empty")]
    [Description("Fail when no test matched (pipe test only)")]
    public bool FailOnEmpty { get; init; }

    /// <summary>Projects the test flags onto the Domain-layer options record.</summary>
    /// <returns>The equivalent <see cref="TestOptions"/>.</returns>
    public TestOptions ToTestOptions() => new(Names, ShowOutput, FailOnEmpty);
}
