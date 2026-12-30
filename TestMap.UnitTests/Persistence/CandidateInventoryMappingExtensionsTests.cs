using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Mapping.Experiment;

namespace TestMap.UnitTests.Persistence;

/// <summary>
/// Tests for <see cref="CandidateInventoryMappingExtensions"/>. Covers round-trip fidelity,
/// </summary>
public sealed class CandidateInventoryMappingExtensionsTests
{
    /// <summary>
    /// ToDomain maps all scalar fields from the entity to the domain model, including
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void ToDomain_MapsAllFields()
    {
        var entity = new CandidateInventoryEntity
        {
            Id = 7,
            SourceMemberId = 100,
            SourceMethodName = "Calculate",
            SourceMethodSignature = "public int Calculate(int x)",
            SelectionStrategy = "Existing",
            IsExperimentEligible = true,
            InitialCoverage = 0.55,
            ComplexityScore = 3.0,
            TestState = "NeedsTestImprovement",
            RecommendedAction = "GenerateNewTest",
            SelectionTime = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc),
            TraceJson = "{}",
        };

        var item = entity.ToDomain();

        Assert.Equal(7, item.Id);
        Assert.Equal(100, item.SourceMemberId);
        Assert.Equal("Calculate", item.SourceMethodName);
        Assert.Equal(TargetSelectionStrategy.Existing, item.SelectionStrategy);
        Assert.True(item.IsExperimentEligible);
        Assert.Equal(0.55, item.InitialCoverage);
        Assert.Equal(3.0, item.ComplexityScore);
        Assert.Equal(CandidateTestState.NeedsTestImprovement, item.TestState);
        Assert.Equal(CandidateActionKind.GenerateNewTest, item.RecommendedAction);
    }

    /// <summary>
    /// SelectionStrategy, TestState, and RecommendedAction are stored as strings and parse
    /// back to the original enum values when the entity is converted to a domain object.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void ToDomain_EnumFieldsRoundtripThroughStringStorage()
    {
        var item = MakeItem();
        item.SelectionStrategy = TargetSelectionStrategy.MetricDrivenImprovement;
        item.TestState = CandidateTestState.NeedsTestImprovement;
        item.RecommendedAction = CandidateActionKind.ImproveExistingTest;

        var entity = item.ToEntity();
        var restored = entity.ToDomain();

        Assert.Equal(TargetSelectionStrategy.MetricDrivenImprovement, restored.SelectionStrategy);
        Assert.Equal(CandidateTestState.NeedsTestImprovement, restored.TestState);
        Assert.Equal(CandidateActionKind.ImproveExistingTest, restored.RecommendedAction);
    }

    /// <summary>
    /// A full round-trip (domain → entity → domain) preserves all fields including the
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void RoundTrip_ToEntity_ToDomain_PreservesAllFields()
    {
        var original = new CandidateInventoryItem
        {
            Id = 1,
            SourceMemberId = 10,
            SourceMethodName = "Process",
            SourceMethodSignature = "public void Process()",
            IsExperimentEligible = true,
            InitialCoverage = 0.33,
            ComplexityScore = 5.5,
            SelectionStrategy = TargetSelectionStrategy.MetricDrivenImprovement,
            TestState = CandidateTestState.NoKnownTest,
            RecommendedAction = CandidateActionKind.GenerateNewTest,
            TraceJson = "{}",
        };

        var restored = original.ToEntity().ToDomain();

        Assert.Equal(original.SourceMethodName, restored.SourceMethodName);
        Assert.Equal(original.IsExperimentEligible, restored.IsExperimentEligible);
        Assert.Equal(original.InitialCoverage, restored.InitialCoverage);
        Assert.Equal(original.ComplexityScore, restored.ComplexityScore);
        Assert.Equal(original.SelectionStrategy, restored.SelectionStrategy);
        Assert.Equal(original.TestState, restored.TestState);
        Assert.Equal(original.RecommendedAction, restored.RecommendedAction);
    }

    // ─── Infrastructure ───────────────────────────────────────────────────────

    private static CandidateInventoryItem MakeItem() => new()
    {
        Id = 1,
        SourceMemberId = 10,
        SourceMethodName = "Method",
        SourceMethodSignature = "public void Method()",
        SelectionStrategy = TargetSelectionStrategy.Existing,
        IsExperimentEligible = true,
        TraceJson = "{}",
    };
}
