namespace DotnetTokenKiller.Domain.Filters;

/// <summary>A contextual filter's output and its verdicts about the run.</summary>
/// <param name="Output">The condensed output.</param>
/// <param name="NoTestsMatched">Whether the run executed no test.</param>
public readonly record struct FilterResult(string Output, bool NoTestsMatched = false)
{
    /// <summary>
    /// Whether <see cref="Output"/> is the compact failure listing a cap asked for, one line per failure in place of
    /// the full one, so the run says where the full listing is even when the cap cuts nothing.
    /// </summary>
    public bool Condensed { get; init; }
}
