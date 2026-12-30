using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef.Entities.Experiment;

namespace TestMap.Persistence.Ef.Mapping.Experiment;

public static class CandidateInventoryMappingExtensions
{
    public static CandidateInventoryItem ToDomain(this CandidateInventoryEntity entity)
    {
        return new CandidateInventoryItem
        {
            Id = entity.Id,
            SourceMemberId = entity.SourceMemberId,
            SourceTestMappingId = entity.SourceTestMappingId,
            ExistingTestMemberId = entity.ExistingTestMemberId,
            SourceMethodName = entity.SourceMethodName,
            SourceMethodSignature = entity.SourceMethodSignature,
            ExistingTestMethodName = entity.ExistingTestMethodName,
            InitialCoverage = entity.InitialCoverage,
            ComplexityScore = entity.ComplexityScore,
            SelectionStrategy = Enum.TryParse<TargetSelectionStrategy>(entity.SelectionStrategy, true, out var strategy)
                ? strategy
                : TargetSelectionStrategy.Existing,
            IsExperimentEligible = entity.IsExperimentEligible,
            IneligibilityReason = entity.IneligibilityReason,
            MetricDrivenScore = entity.MetricDrivenScore,
            ExpectedMetricDelta = entity.ExpectedMetricDelta,
            MetricGuardrailStatus = entity.MetricGuardrailStatus,
            MetricSelectionReason = entity.MetricSelectionReason,
            TestState = Enum.TryParse<CandidateTestState>(entity.TestState, true, out var testState)
                ? testState
                : CandidateTestState.Unknown,
            RecommendedAction = Enum.TryParse<CandidateActionKind>(entity.RecommendedAction, true, out var action)
                ? action
                : CandidateActionKind.None,
            TestStateReason = entity.TestStateReason,
            SelectionTime = entity.SelectionTime,
            CreatedAt = entity.CreatedAt,
            BaselineTestRunId = entity.BaselineTestRunId,
            ContextEvidenceKind = entity.ContextEvidenceKind,
            ContextEvidenceSummary = entity.ContextEvidenceSummary,
            AccessPathStrategy = entity.AccessPathStrategy,
            TraceJson = entity.TraceJson
        };
    }

    public static CandidateInventoryEntity ToEntity(this CandidateInventoryItem item)
    {
        return new CandidateInventoryEntity
        {
            Id = item.Id,
            SourceMemberId = item.SourceMemberId,
            SourceTestMappingId = item.SourceTestMappingId,
            ExistingTestMemberId = item.ExistingTestMemberId,
            SourceMethodName = item.SourceMethodName,
            SourceMethodSignature = item.SourceMethodSignature,
            ExistingTestMethodName = item.ExistingTestMethodName,
            InitialCoverage = item.InitialCoverage,
            ComplexityScore = item.ComplexityScore,
            SelectionStrategy = item.SelectionStrategy.ToString(),
            IsExperimentEligible = item.IsExperimentEligible,
            IneligibilityReason = item.IneligibilityReason,
            MetricDrivenScore = item.MetricDrivenScore,
            ExpectedMetricDelta = item.ExpectedMetricDelta,
            MetricGuardrailStatus = item.MetricGuardrailStatus,
            MetricSelectionReason = item.MetricSelectionReason,
            TestState = item.TestState.ToString(),
            RecommendedAction = item.RecommendedAction.ToString(),
            TestStateReason = item.TestStateReason,
            SelectionTime = item.SelectionTime == default ? DateTime.UtcNow : item.SelectionTime,
            CreatedAt = item.CreatedAt == default ? DateTime.UtcNow : item.CreatedAt,
            BaselineTestRunId = item.BaselineTestRunId,
            ContextEvidenceKind = item.ContextEvidenceKind,
            ContextEvidenceSummary = item.ContextEvidenceSummary,
            AccessPathStrategy = item.AccessPathStrategy,
            TraceJson = item.TraceJson
        };
    }
}
