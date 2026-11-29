namespace DotnetTokenKiller.Domain.Tracking;

/// <summary>
/// The arithmetic of a run's read baseline: what the reader of the run would have received without dtk.
/// </summary>
public static class ReadBaseline
{
    /// <summary>The most tokens of a run's raw output, capped or not, a reader is assumed to read.</summary>
    public const int ReaderLimitTokens = 8000;

    /// <summary>The baseline of an uncapped run: its raw tokens, at most <see cref="ReaderLimitTokens"/>.</summary>
    /// <param name="rawTokens">The tokens in the raw output.</param>
    /// <returns>The smaller of <paramref name="rawTokens"/> and <see cref="ReaderLimitTokens"/>.</returns>
    public static int Uncapped(int rawTokens) => Math.Min(rawTokens, ReaderLimitTokens);

    /// <summary>The share of a baseline that dtk saved the reader.</summary>
    /// <param name="baselineTokens">The tokens the reader would have received without dtk.</param>
    /// <param name="readTokens">The tokens the reader received.</param>
    /// <returns>
    /// The net saving as a percentage of the baseline, or <see langword="null"/> when the baseline is not positive
    /// or the saving is negative.
    /// </returns>
    public static double? SavedPercentage(long baselineTokens, long readTokens)
    {
        if (baselineTokens <= 0 || readTokens > baselineTokens)
        {
            return null;
        }

        return (baselineTokens - readTokens) * 100.0 / baselineTokens;
    }
}
