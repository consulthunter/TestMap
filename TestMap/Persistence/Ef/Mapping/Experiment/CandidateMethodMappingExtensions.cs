using TestMap.Models.Experiment;
using TestMap.Persistence.Ef.Entities.Experiment;

namespace TestMap.Persistence.Ef.Mapping.Experiment;

public static class CandidateMethodMappingExtensions
{
    /// <summary>The method, with what its selection knows about it. The query has to include the selection's row.</summary>
    public static CandidateMethod ToDomain(this CandidateMethodEntity entity)
    {
        var selected = entity.CandidateInventory?.ToDomain()
                       ?? throw new InvalidOperationException(
                           $"Candidate method '{entity.Id}' was read without its row of the selection.");
        return new CandidateMethod
        {
            Id = entity.Id,
            ExperimentRunId = entity.ExperimentRunId,
            CandidateInventoryId = entity.CandidateInventoryId,
            Objective = selected.Objective,
            TargetKind = selected.TargetKind,
            TargetName = selected.TargetName,
            TargetTestMemberIds = selected.TargetTestMemberIds,
            MemberId = selected.SourceMemberId ?? selected.TargetTestMemberIds.FirstOrDefault(),
            ExistingTestMemberId = selected.ExistingTestMemberId,
            MethodName = selected.SourceMethodName,
            Signature = selected.SourceMethodSignature,
            ExistingTestMethodName = selected.ExistingTestMethodName,
            BaselineCoverage = selected.InitialCoverage,
            ComplexityScore = selected.ComplexityScore,
            MetricDrivenScore = selected.MetricDrivenScore,
            ExpectedMetricDelta = selected.ExpectedMetricDelta,
            MetricGuardrailStatus = selected.MetricGuardrailStatus,
            MetricSelectionReason = selected.MetricSelectionReason,
            TestState = selected.TestState,
            RecommendedAction = selected.RecommendedAction,
            TestStateReason = selected.TestStateReason,
            SelectionTime = selected.SelectionTime
        };
    }

    public static CandidateMethodEntity ToEntity(this CandidateMethod candidateMethod)
    {
        return new CandidateMethodEntity
        {
            Id = candidateMethod.Id,
            ExperimentRunId = candidateMethod.ExperimentRunId,
            CandidateInventoryId = candidateMethod.CandidateInventoryId
                                   ?? throw new InvalidOperationException(
                                       $"Candidate method '{candidateMethod.MethodName}' isn't in a saved selection.")
        };
    }
}
