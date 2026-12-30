using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef.Entities.Experiment;

namespace TestMap.Persistence.Ef.Mapping.Experiment;

public static class CandidateInventoryMappingExtensions
{
    /// <summary>The row, with the tests of a group. The query has to include those.</summary>
    public static CandidateInventoryItem ToDomain(this CandidateInventoryEntity entity)
    {
        return new CandidateInventoryItem
        {
            Id = entity.Id,
            ExperimentRunId = entity.ExperimentRunId,
            Task = entity.Task,
            SubjectKind = Enum.Parse<SubjectKind>(entity.SubjectKind),
            SubjectName = entity.SubjectName,
            SubjectTestMemberIds = entity.Tests.Select(x => x.TestMemberId).Order().ToList(),
            SourceMemberId = entity.SourceMemberId ?? 0,
            SourceTestMappingId = entity.SourceTestMappingId,
            ExistingTestMemberId = entity.ExistingTestMemberId,
            SourceMethodName = entity.SourceMethodName,
            SourceMethodSignature = entity.SourceMethodSignature,
            ExistingTestMethodName = entity.ExistingTestMethodName,
            InitialCoverage = entity.InitialCoverage,
            Gaps = entity.GapReason.Length > 0
                ? new CandidateGaps(entity.HasCoverageGap, entity.HasMutationGap, entity.GapReason)
                : null,
            GapGroup = entity.GapGroup == null ? null : Enum.Parse<GapGroup>(entity.GapGroup),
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
            ExperimentRunId = item.ExperimentRunId,
            Task = item.Task,
            SubjectKind = item.SubjectKind.ToString(),
            SubjectName = item.SubjectName,
            Tests = item.SubjectTestMemberIds.Select(x => new CandidateTestEntity { TestMemberId = x }).ToList(),
            SourceMemberId = item.SourceMemberId > 0 ? item.SourceMemberId : null,
            SourceTestMappingId = item.SourceTestMappingId,
            ExistingTestMemberId = item.ExistingTestMemberId,
            SourceMethodName = item.SourceMethodName,
            SourceMethodSignature = item.SourceMethodSignature,
            ExistingTestMethodName = item.ExistingTestMethodName,
            InitialCoverage = item.InitialCoverage,
            HasCoverageGap = item.Gaps?.Coverage,
            HasMutationGap = item.Gaps?.Mutation,
            GapGroup = item.GapGroup?.ToString(),
            GapReason = item.Gaps?.Reason ?? string.Empty,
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
            BaselineTestRunId = item.BaselineTestRunId,
            ContextEvidenceKind = item.ContextEvidenceKind,
            ContextEvidenceSummary = item.ContextEvidenceSummary,
            AccessPathStrategy = item.AccessPathStrategy,
            TraceJson = item.TraceJson
        };
    }
}
