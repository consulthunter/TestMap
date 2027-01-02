namespace TestMap.Models.Configuration.Testing.Generation;

public class TestAcceptanceConfig
{
    public bool RequireCompilationSuccess { get; set; } = true;
    public bool RequireTestsToRun { get; set; } = true;
    public bool RequireAllTestsPass { get; set; } = true;

    /// <summary>
    /// Null, the default, wants coverage or the mutation score to get better. True wants coverage itself to get better, and
    /// false wants neither.
    /// </summary>
    public bool? RequireCoverageImprovement { get; set; }

    /// <summary>By how much coverage has to get better to count, from 0 to 1.</summary>
    public double MinCoverageImprovement { get; set; } = 0.0;
}
