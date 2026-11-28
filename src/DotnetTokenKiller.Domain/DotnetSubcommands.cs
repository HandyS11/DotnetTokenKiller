namespace DotnetTokenKiller.Domain;

/// <summary>
/// The dotnet subcommands dtk filters. This is the single source of truth: CLI routing, shell
/// completion, the keyed filter registrations, and the <c>dtk hook</c> rewrite all derive
/// from it, so a new subcommand cannot be half-added.
/// </summary>
/// <remarks>
/// Adding a subcommand touches every one of these, in order:
/// <list type="number">
///   <item><description>Add the <c>const</c> and an <see cref="Ordered"/> entry here.</description></item>
///   <item><description>
///   Add the filter class, its <see cref="Filters.FilterKeys"/> constant, and its
///   <c>AddKeyedTransient</c> registration in <c>ServiceCollectionExtensions.AddApplication</c>.
///   </description></item>
///   <item><description>
///   Add the <c>Dotnet*Command</c> and its registration in <c>CliConfigurator</c>.
///   </description></item>
///   <item><description>
///   Check <c>CompletionCommand.CompletionCandidates</c> — a multi-token subcommand contributes only
///   its first token, and completing the remaining tokens is not implemented.
///   </description></item>
///   <item><description>
///   Check <c>SharedInstructionArtifacts.SkillMarkdown</c>. Its frontmatter <c>description:</c> is Claude
///   Code's <em>skill-trigger</em> text — a subcommand missing from it means the installed skill
///   never surfaces for that intent, which nothing inside dtk can observe. It and the skill's
///   example block are both derived, and pinned by <c>SubcommandBindingTests</c>.
///   </description></item>
///   <item><description>
///   Update the pinned literals in <c>SubcommandBindingTests</c> (including
///   <c>SubcommandBindingTests.HookRewrite_CoversExactlyTheCanonicalSubcommands</c>),
///   <c>DotnetSubcommandsTests</c>, <c>AiderIntegratorTests</c>, and <c>GitHubCopilotIntegratorTests</c>
///   — the last two pin fully rendered instruction text, not just the list — and accept the CLI help
///   snapshots.
///   </description></item>
///   <item><description>
///   Add an example line to <c>IntegrationInstructions.UsageBody</c>. The prose lists themselves are
///   generated from <see cref="Ordered"/> and guarded by
///   <c>SubcommandBindingTests.IntegrationProse_ListsEveryCanonicalSubcommand</c>, so they need no
///   hand-editing — but that test's pinned literals do.
///   </description></item>
///   <item><description>
///   Check <c>PipeCommand</c>'s "Available: …" error lines. They render <see cref="Ordered"/> joined
///   with ", " and wrapped between names at 80 columns, so no name is folded across lines, which
///   <c>PipeIntegrationTests.Pipe_UnknownSubcommand_FailsWithKnownListAsync</c> checks for.
///   </description></item>
///   <item><description>
///   Decide whether the subcommand runs a tool that owns the short options: if so, add it to
///   <see cref="ToolBacked"/>. Then check <c>PassthroughSubcommands</c>: a run that prompts
///   (<c>IsInteractiveFilteredRun</c>) or prints output for a program to read (<c>IsMachineReadableRun</c>) must
///   stay unfiltered.
///   </description></item>
/// </list>
/// </remarks>
public static class DotnetSubcommands
{
    /// <summary>The <c>dotnet build</c> subcommand.</summary>
    public const string Build = "build";

    /// <summary>The <c>dotnet test</c> subcommand.</summary>
    public const string Test = "test";

    /// <summary>The <c>dotnet restore</c> subcommand.</summary>
    public const string Restore = "restore";

    /// <summary>The <c>dotnet clean</c> subcommand.</summary>
    public const string Clean = "clean";

    /// <summary>The <c>dotnet format</c> subcommand.</summary>
    public const string Format = "format";

    /// <summary>The <c>dotnet list package</c> subcommand.</summary>
    /// <remarks>
    /// Two tokens, unlike every other entry.
    /// <see cref="TryMatch(IReadOnlyList{string}, out SubcommandMatch)"/> exists for this: matching
    /// only <c>args[1]</c> would capture <c>dotnet list reference</c>, which dtk must forward
    /// untouched.
    /// </remarks>
    public const string ListPackage = "list package";

    /// <summary>The <c>dotnet publish</c> subcommand.</summary>
    public const string Publish = "publish";

    /// <summary>The <c>dotnet pack</c> subcommand.</summary>
    public const string Pack = "pack";

    /// <summary>The <c>dotnet tool restore</c> subcommand.</summary>
    /// <remarks>A dotnet verb, so dtk's options follow the same rules as on <see cref="Restore"/>.</remarks>
    public const string ToolRestore = "tool restore";

    /// <summary>The <c>dotnet ef migrations</c> subcommand (the Entity Framework Core tool).</summary>
    public const string EfMigrations = "ef migrations";

    /// <summary>The <c>dotnet ef database</c> subcommand (the Entity Framework Core tool).</summary>
    public const string EfDatabase = "ef database";

    /// <summary>The <c>dotnet stryker</c> subcommand (the Stryker.NET mutation-testing tool).</summary>
    public const string Stryker = "stryker";

    /// <summary>The <c>dotnet jb cleanupcode</c> subcommand (the ReSharper command-line tools).</summary>
    public const string JbCleanupCode = "jb cleanupcode";

    /// <summary>
    /// Canonical display order, used for CLI routing, help, and completion. Changing this order
    /// changes the order commands are listed in <c>dtk dotnet --help</c>.
    /// </summary>
    public static readonly IReadOnlyList<string> Ordered =
    [
        Build, Test, Restore, Clean, Format, ListPackage, Publish, Pack, ToolRestore, EfMigrations, EfDatabase,
        Stryker, JbCleanupCode
    ];

    /// <summary>
    /// The subcommands that run a tool rather than a dotnet verb. The tool owns every short option and
    /// <c>--verbose</c>, <c>--quiet</c> and <c>--help</c> (ef's <c>-v</c> is its verbose flag, Stryker's
    /// <c>-v &lt;version&gt;</c> takes a value, jb's <c>-v</c> prints its version), so on these dtk reads only its
    /// long, dtk-only options, and passes the tool's help through.
    /// </summary>
    public static readonly IReadOnlySet<string> ToolBacked =
        new HashSet<string>(StringComparer.Ordinal) { EfMigrations, EfDatabase, Stryker, JbCleanupCode };

    /// <summary>
    /// The subcommands whose filter needs more than the saved text of a run: <c>stryker</c> reads a report file and
    /// <c>jb cleanupcode</c> compares a snapshot of the target's files taken before and after. <c>dtk log … --filtered</c>
    /// cannot reproduce their output, so a capped run's footer keeps pointing at plain <c>dtk log</c> for them.
    /// </summary>
    public static readonly IReadOnlySet<string> NotRefilterableFromLog =
        new HashSet<string>(StringComparer.Ordinal) { Stryker, JbCleanupCode };

    /// <summary>
    /// The subcommands that dotnet gives a project or solution between their words, and nowhere else:
    /// <c>dotnet list &lt;PROJECT | SOLUTION&gt; package</c> (dotnet rejects <c>dotnet list package ISDM.slnx</c>).
    /// <see cref="TryMatch(IReadOnlyList{string}, out SubcommandMatch)"/> matches them with that word in place.
    /// </summary>
    public static readonly IReadOnlySet<string> TargetBetweenWords =
        new HashSet<string>(StringComparer.Ordinal) { ListPackage };

    /// <summary>
    /// The canonical names as a case-insensitive set, for asserting membership and binding other
    /// restatements of the list back to it.
    /// </summary>
    /// <remarks>
    /// Not usable for routing an argument list: a multi-token name such as <c>list package</c> is one
    /// entry here, so <c>All.Contains(args[1])</c> would never match it. Use
    /// <see cref="TryMatch(IReadOnlyList{string}, out SubcommandMatch)"/> for that.
    /// </remarks>
    public static readonly IReadOnlySet<string> All =
        new HashSet<string>(Ordered, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Ordinal alphabetical order. The hook rewrite tries subcommands longest first and, among
    /// equal lengths, in this order.
    /// </summary>
    public static readonly IReadOnlyList<string> Sorted = [.. Ordered.Order(StringComparer.Ordinal)];

    /// <summary>
    /// Candidate token sequences, longest first. Precomputed for the public
    /// <see cref="TryMatch(IReadOnlyList{string}, out SubcommandMatch)"/> overload so routing every
    /// invocation does not re-split the canonical list.
    /// </summary>
    private static readonly IReadOnlyList<string[]> OrderedMatchers = BuildMatchers(Ordered);

    /// <summary>
    /// Matches the leading tokens of <paramref name="args"/> against the canonical subcommands. A subcommand in
    /// <see cref="TargetBetweenWords"/> also matches with one word that is not an option between its own
    /// (<c>["list", "ISDM.slnx", "package"]</c>): the match then consumes it too, and
    /// <see cref="SubcommandMatch.TargetIndex"/> says where it is.
    /// </summary>
    /// <param name="args">Arguments starting at the subcommand, e.g. <c>["list", "package", "--outdated"]</c>.</param>
    /// <param name="match">The canonical name and consumed token count, or <see langword="default"/>.</param>
    /// <returns><see langword="true"/> when a canonical subcommand matched.</returns>
    public static bool TryMatch(IReadOnlyList<string> args, out SubcommandMatch match) =>
        TryMatchCore(args, OrderedMatchers, out match);

    /// <summary>
    /// Matches against an explicit candidate list. Exists so multi-token matching is testable
    /// independently of whichever subcommands happen to be canonical today.
    /// </summary>
    /// <param name="args">Arguments starting at the subcommand.</param>
    /// <param name="candidateNames">Canonical names to match against, space-separated for multi-token.</param>
    /// <param name="match">The canonical name and consumed token count, or <see langword="default"/>.</param>
    /// <returns><see langword="true"/> when a candidate matched.</returns>
    internal static bool TryMatch(
        IReadOnlyList<string> args,
        IReadOnlyList<string> candidateNames,
        out SubcommandMatch match)
    {
        ArgumentNullException.ThrowIfNull(candidateNames);
        return TryMatchCore(args, BuildMatchers(candidateNames), out match);
    }

    private static IReadOnlyList<string[]> BuildMatchers(IReadOnlyList<string> names) =>
        [.. names.Select(name => name.Split(' ')).OrderByDescending(tokens => tokens.Length)];

    private static bool TryMatchCore(
        IReadOnlyList<string> args,
        IReadOnlyList<string[]> matchers,
        out SubcommandMatch match)
    {
        ArgumentNullException.ThrowIfNull(args);

        var tokens = matchers.FirstOrDefault(candidate => StartsWith(args, candidate));
        if (tokens is not null)
        {
            match = new SubcommandMatch(string.Join(' ', tokens), tokens.Length);
            return true;
        }

        tokens = matchers.FirstOrDefault(candidate => StartsWithTargetBetween(args, candidate));
        if (tokens is not null)
        {
            match = new SubcommandMatch(string.Join(' ', tokens), tokens.Length + 1, TargetIndex: 1);
            return true;
        }

        match = default;
        return false;
    }

    /// <summary>
    /// Whether <paramref name="args"/> starts with a <see cref="TargetBetweenWords"/> subcommand's first word, a
    /// project or solution (a word that is not an option), then the rest of its words.
    /// </summary>
    /// <param name="args">Arguments starting at the subcommand.</param>
    /// <param name="tokens">A candidate's words.</param>
    private static bool StartsWithTargetBetween(IReadOnlyList<string> args, string[] tokens) =>
        tokens.Length > 1
        && TargetBetweenWords.Contains(string.Join(' ', tokens))
        && args.Count > tokens.Length
        && IsTarget(args[1])
        && string.Equals(args[0], tokens[0], StringComparison.OrdinalIgnoreCase)
        && !tokens.Skip(1).Where((token, i) => !string.Equals(args[i + 2], token, StringComparison.OrdinalIgnoreCase))
            .Any();

    /// <summary>Whether <paramref name="token"/> can name a project or solution: it is not empty and not an option.</summary>
    /// <param name="token">An argument.</param>
    public static bool IsTarget(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return token.Length > 0 && token[0] != '-';
    }

    private static bool StartsWith(IReadOnlyList<string> args, string[] tokens) =>
        args.Count >= tokens.Length &&
        !tokens.Where((token, i) => !string.Equals(args[i], token, StringComparison.OrdinalIgnoreCase)).Any();
}
