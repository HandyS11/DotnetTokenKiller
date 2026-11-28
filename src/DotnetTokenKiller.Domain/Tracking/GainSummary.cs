namespace DotnetTokenKiller.Domain.Tracking;

/// <summary>Aggregated token-savings summary across one or more commands.</summary>
/// <param name="TotalCommands">Total number of commands run.</param>
/// <param name="TotalInputTokens">Sum of raw output tokens across all commands.</param>
/// <param name="TotalOutputTokens">Sum of filtered output tokens across all commands.</param>
/// <param name="TotalSavedTokens">Total tokens saved across all commands.</param>
/// <param name="AverageSavingsPercentage">Average savings percentage across command types.</param>
/// <param name="CommandDetails">Per-command breakdown.</param>
/// <param name="TotalExecutionTime">Total wall-clock execution time across all commands.</param>
public sealed record GainSummary(
    int TotalCommands,
    long TotalInputTokens,
    long TotalOutputTokens,
    long TotalSavedTokens,
    double AverageSavingsPercentage,
    IReadOnlyDictionary<string, CommandGainDetail> CommandDetails,
    TimeSpan TotalExecutionTime = default)
{
    /// <summary>
    /// What the readers of these runs would have received without dtk: each run's recorded read baseline, or the
    /// estimate <c>min(input, <see cref="ReadBaseline.ReaderLimitTokens"/>)</c> for a run that has none.
    /// </summary>
    public long TotalBaselineTokens { get; init; }

    /// <summary>The number of runs whose baseline is the estimate because none was recorded.</summary>
    public int EstimatedBaselineRuns { get; init; }

    /// <summary>The raw output tokens of the typical run: the upper middle of the runs ordered by that figure.</summary>
    public int MedianInputTokens { get; init; }

    /// <summary>The filtered output tokens of the typical run: the upper middle of the runs ordered by that figure.</summary>
    public int MedianOutputTokens { get; init; }

    /// <summary>Tokens saved against the read baseline: <see cref="TotalBaselineTokens"/> minus the output.</summary>
    public long ReadSavedTokens => TotalBaselineTokens - TotalOutputTokens;

    /// <summary>The net saving as a share of the read baseline, or <see langword="null"/> for no baseline or a loss.</summary>
    public double? ReadSavingsPercentage => ReadBaseline.SavedPercentage(TotalBaselineTokens, TotalOutputTokens);
}
