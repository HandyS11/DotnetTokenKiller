namespace DotnetTokenKiller.Domain.Tracking;

/// <summary>Token-savings detail for a single command type.</summary>
/// <param name="RunCount">Number of times this command was run.</param>
/// <param name="TotalInputTokens">Total raw output tokens.</param>
/// <param name="TotalOutputTokens">Total filtered output tokens.</param>
/// <param name="TotalSavedTokens">Total tokens saved.</param>
/// <param name="AverageSavingsPercentage">Average savings percentage.</param>
/// <param name="SuccessDetail">Detail for runs that exited with code 0, or <see langword="null"/> if not available.</param>
/// <param name="FailureDetail">Detail for runs that exited with a non-zero code, or <see langword="null"/> if none.</param>
/// <param name="TotalExecutionTime">Total wall-clock execution time across these runs.</param>
public sealed record CommandGainDetail(
    int RunCount,
    long TotalInputTokens,
    long TotalOutputTokens,
    long TotalSavedTokens,
    double AverageSavingsPercentage,
    CommandGainDetail? SuccessDetail = null,
    CommandGainDetail? FailureDetail = null,
    TimeSpan TotalExecutionTime = default)
{
    /// <summary>What the readers of these runs would have received without dtk (see <see cref="GainSummary"/>).</summary>
    public long TotalBaselineTokens { get; init; }

    /// <summary>Tokens saved against the read baseline: <see cref="TotalBaselineTokens"/> minus the output.</summary>
    public long ReadSavedTokens => TotalBaselineTokens - TotalOutputTokens;

    /// <summary>The net saving as a share of the read baseline, or <see langword="null"/> for no baseline or a loss.</summary>
    public double? ReadSavingsPercentage => ReadBaseline.SavedPercentage(TotalBaselineTokens, TotalOutputTokens);
}
