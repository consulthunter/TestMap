using System.Text.Json.Serialization;

namespace TestMap.Models.Configuration.Testing.Generation;

public class TargetSelectionConfig
{
    private TargetSelectionStrategy? _strategy;

    public TargetSelectionStrategy Strategy
    {
        get => _strategy ?? TargetSelectionStrategy.Existing;
        set => _strategy = value;
    }

    /// <summary>Whether the config sets the strategy, as opposed to leaving it at its default.</summary>
    [JsonIgnore]
    public bool NamesStrategy => _strategy != null;

    public int CandidateLimit { get; set; } = 20;

    /// <summary>As <see cref="ExperimentConfig.CandidateGaps"/>, for <c>generate-tests</c>.</summary>
    public GapSelectionConfig CandidateGaps { get; set; } = new();

    /// <summary>The seed of the order in which <c>generate-tests</c> takes the methods. Without one it is always the same.</summary>
    public int? RandomSeed { get; set; }
    public MetricDrivenImprovementConfig MetricDrivenImprovement { get; set; } = new();
    /// <summary>Max hops through test-support code before the BFS must reach a production member.</summary>
    public int MaxTestCodeDepth { get; set; } = 3;
    /// <summary>Max hops through production code after a test reaches a production entrypoint.</summary>
    public int MaxProductionCallDepth { get; set; } = 3;
    /// <summary>Max production call hops to walk backward when pairing candidates with existing tests.</summary>
    public int MaxIndirectInvocationDepth { get; set; } = 2;
}
