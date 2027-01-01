namespace TestMap.Models.Experiment;

/// <summary>The group that a method counts in, so that it counts once.</summary>
public enum GapGroup
{
    /// <summary>It has a coverage gap, and perhaps a mutation gap too.</summary>
    Coverage,

    /// <summary>It has only a mutation gap, or the config asks for no other.</summary>
    Mutation,

    /// <summary>No test reaches it, and none is linked to it.</summary>
    Untested
}

/// <summary>What the repository's own tests leave open in a method.</summary>
/// <param name="Coverage">Whether its line coverage is in the range of the config. Null when it wasn't measured.</param>
/// <param name="Mutation">Whether a mutant was reached and survived. Null when its mutants weren't measured.</param>
/// <param name="Reason">Both in words.</param>
/// <param name="Reached">Whether a test ran any part of it, by its coverage or its mutants. Null when neither was measured.</param>
public sealed record CandidateGaps(bool? Coverage, bool? Mutation, string Reason, bool? Reached = null);
