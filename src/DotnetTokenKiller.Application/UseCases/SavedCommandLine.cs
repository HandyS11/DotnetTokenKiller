using DotnetTokenKiller.Domain;

namespace DotnetTokenKiller.Application.UseCases;

/// <summary>The subcommand and arguments a saved log's command line holds.</summary>
/// <param name="Slug">The canonical subcommand name, e.g. <c>list package</c>.</param>
/// <param name="Arguments">The tokens after the subcommand.</param>
public readonly record struct SavedCommand(string Slug, IReadOnlyList<string> Arguments);

/// <summary>Reads the command line a tee log's header records.</summary>
public static class SavedCommandLine
{
    /// <summary>Resolves a saved command line to the filtered subcommand it ran and that run's arguments.</summary>
    /// <param name="commandLine">The header's command line, e.g. <c>dotnet test tests/App.Tests --no-build</c>.</param>
    /// <param name="command">The subcommand and its arguments; default when none matches.</param>
    /// <returns><see langword="true"/> when the line begins with a subcommand dtk filters.</returns>
    public static bool TryParse(string commandLine, out SavedCommand command)
    {
        ArgumentNullException.ThrowIfNull(commandLine);

        var tokens = commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var start = tokens.Length > 0 && tokens[0] == "dotnet" ? 1 : 0;
        var rest = tokens[start..];
        if (!DotnetSubcommands.TryMatch(rest, out var match))
        {
            command = default;
            return false;
        }

        command = new SavedCommand(match.Name, rest[match.TokenCount..]);
        return true;
    }
}
