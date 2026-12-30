namespace TestMap.Models.Configuration.Testing.Generation;

public class TargetSelectionConfig
{
    /// <summary><c>Existing</c> when it isn't set.</summary>
    public TargetSelectionStrategy? Strategy { get; set; }
    public int CandidateLimit { get; set; } = 20;
    public MetricDrivenImprovementConfig MetricDrivenImprovement { get; set; } = new();
    /// <summary>Max hops through test-support code before the BFS must reach a production member.</summary>
    public int MaxTestCodeDepth { get; set; } = 3;
    /// <summary>Max hops through production code after a test reaches a production entrypoint.</summary>
    public int MaxProductionCallDepth { get; set; } = 3;
    /// <summary>Max production call hops to walk backward when pairing candidates with existing tests.</summary>
    public int MaxIndirectInvocationDepth { get; set; } = 2;
}
