using TestMap.Models.Experiment;

namespace TestMap.Services.TestGeneration.TargetSelection;

/// <param name="LineRate">The line coverage, from 0 to 1. Null when it wasn't measured.</param>
/// <param name="Gaps">What its tests leave open.</param>
/// <param name="GapGroup">The group that it counts in.</param>
public sealed record CandidateSelectionRow(
    int Id,
    string Name,
    string FullString,
    double? LineRate,
    double Complexity,
    CandidateGaps? Gaps = null,
    GapGroup? GapGroup = null);
