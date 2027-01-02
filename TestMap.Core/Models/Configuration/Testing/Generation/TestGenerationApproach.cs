namespace TestMap.Models.Configuration.Testing.Generation;

public enum TestGenerationApproach
{
    Naive,
    MetricsDriven,
    ActionAware,

    /// <summary>
    /// No model: TestMap takes out the tests that the others make redundant. It is what a model is compared with, and runs
    /// once for a candidate, whatever the other settings are.
    /// </summary>
    Deletion
}
