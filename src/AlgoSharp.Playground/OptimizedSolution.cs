namespace AlgoSharp.Playground;

/// <summary>
/// An efficient reference implementation a learner can reveal, run and visualize next to their own code.
/// Built-in ones come from <see cref="OptimizedCatalog"/>; imported problems may carry their own.
/// </summary>
public sealed record OptimizedSolution
{
    public string Approach { get; init; } = "";
    public string Code { get; init; } = "";
    /// <summary>E.g. "O(n)"; state best/average/worst when they differ.</summary>
    public string TimeComplexity { get; init; } = "";
    public string SpaceComplexity { get; init; } = "";
    public string Explanation { get; init; } = "";
    public string? TradeOffs { get; init; }

    /// <summary>
    /// True only when the code was checked against trusted answers: AlgoSharp's test suite for built-in problems,
    /// or a passing graded run against the problem's verified tests for imported ones. Imports always start false.
    /// </summary>
    public bool Verified { get; init; }

    /// <summary>How (or why not) it was verified, shown next to the badge.</summary>
    public string? VerificationNote { get; init; }
}
