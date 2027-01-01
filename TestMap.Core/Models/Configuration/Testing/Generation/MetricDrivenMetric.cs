namespace TestMap.Models.Configuration.Testing.Generation;

/// <summary>
/// The numbers are fixed because a config may use them instead of the names: 8 was FlakyTestCount, which
/// version 4 removed (see RetiredConfigValues).
/// </summary>
public enum MetricDrivenMetric
{
    MutationScore = 0,
    SurvivingMutants = 1,
    LineCoverage = 2,
    BranchCoverage = 3,
    UncoveredPublicMethods = 4,
    CoverageGaps = 5,
    SourceMethodsWithNoTests = 6,
    TestSmellCount = 7,
    AssertionQuality = 9
}