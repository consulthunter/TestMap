namespace TestMap.Models.Configuration;

/// <summary>The settings for choosing candidates that not every task can use.</summary>
public enum CandidateSetting
{
    /// <summary><c>CandidateSelectionStrategy</c> of an experiment, <c>TargetSelection.Strategy</c> of <c>generate-tests</c>.</summary>
    SelectionStrategy,

    /// <summary><c>MinCoverageThreshold</c> and <c>MaxCoverageThreshold</c>.</summary>
    CoverageThreshold,

    /// <summary><c>CandidateGaps</c>.</summary>
    Gaps,

    /// <summary><c>CandidateSmells</c>.</summary>
    Smells
}

/// <param name="Name">The setting as it stands in the config.</param>
public sealed record NamedCandidateSetting(CandidateSetting Setting, string Name);
