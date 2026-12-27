using System.Text.Json;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Models.Rules;
using TestMap.Rules;
using TestMap.Rules.Generation;

namespace TestMap.Services.Experiment.Execution;

public sealed class ExperimentResumeService : IExperimentResumeService
{
    public string BuildStableKey(
        string resumeGroupId,
        string repositoryIdentity,
        string commitHash,
        TestGenerationObjective objective,
        CandidateMethod candidateMethod,
        GenerationExperimentMatrixItem matrixItem)
    {
        var key = string.Join(
            "|",
            Normalize(resumeGroupId),
            Normalize(repositoryIdentity),
            Normalize(commitHash),
            objective,
            BuildCandidateIdentity(candidateMethod),
            matrixItem.Provider,
            Normalize(matrixItem.ModelName),
            matrixItem.Approach,
            matrixItem.MetricsPath?.ToString() ?? "none",
            matrixItem.ContextMode,
            matrixItem.BudgetMode,
            Normalize(matrixItem.Steps.VariantId));

        // Provider plus model identifies an arm on its own unless two arms share both and differ
        // only by endpoint, so the arm id is appended to disambiguate. It is omitted when the arm
        // id is just the provider name — the arm a config without an explicit LlmArms list
        // produces — so those configs keep the keys they already have in the database and stay
        // resumable across this change.
        return string.Equals(matrixItem.ArmId, matrixItem.Provider.ToString(), StringComparison.Ordinal) ||
               string.IsNullOrWhiteSpace(matrixItem.ArmId)
            ? key
            : string.Join("|", key, Normalize(matrixItem.ArmId));
    }

    public ExperimentMatrixWorkItem CreateWorkItem(
        int experimentRunId,
        string resumeGroupId,
        string repositoryIdentity,
        string commitHash,
        TestGenerationObjective objective,
        CandidateMethod candidateMethod,
        GenerationExperimentMatrixItem matrixItem)
    {
        return new ExperimentMatrixWorkItem
        {
            ExperimentRunId = experimentRunId,
            CandidateMethodId = candidateMethod.Id,
            MemberId = candidateMethod.MemberId,
            StableKey = BuildStableKey(resumeGroupId, repositoryIdentity, commitHash, objective, candidateMethod, matrixItem),
            Status = ExperimentMatrixWorkItemStatus.Pending,
            Provider = matrixItem.Provider,
            ModelName = matrixItem.ModelName,
            Objective = objective,
            Approach = matrixItem.Approach,
            MetricsPath = matrixItem.MetricsPath,
            ContextMode = matrixItem.ContextMode,
            BudgetMode = matrixItem.BudgetMode,
            AblationVariantId = matrixItem.Steps.VariantId,
            StepConfigJson = JsonSerializer.Serialize(matrixItem.Steps),
            CreatedAt = DateTime.UtcNow
        };
    }

    public ExperimentResumeDecision Evaluate(
        ExperimentMatrixWorkItem workItem,
        ExperimentResumeConfig config,
        DateTime utcNow)
    {
        var decisions = new List<RuleDecisionRecord>
        {
            Decision(
                GenerationExperimentRuleDefinitions.ResumeAttemptKeyGenerated,
                "ResumeAttemptKeyGenerated",
                "Attempt key generated from deterministic matrix values.",
                RuleDecisionFactory.CreateEvidence("ExperimentMatrixWorkItem", "StableKey", workItem.StableKey))
        };

        if (!config.Enabled)
        {
            return new ExperimentResumeDecision
            {
                WorkItem = workItem,
                ShouldExecute = true,
                RuleDecisions = decisions
            };
        }

        if (workItem.Status == ExperimentMatrixWorkItemStatus.Completed)
        {
            decisions.Add(Decision(
                GenerationExperimentRuleDefinitions.ResumeCompletedItemSkipped,
                "ResumeCompletedItemSkipped",
                "Matrix item skipped because a completed result already exists."));

            return new ExperimentResumeDecision
            {
                WorkItem = workItem,
                ShouldExecute = false,
                RuleDecisions = decisions
            };
        }

        if (workItem.Status == ExperimentMatrixWorkItemStatus.Failed && !config.RetryFailed)
        {
            decisions.Add(Decision(
                GenerationExperimentRuleDefinitions.ResumeFailedItemSkipped,
                "ResumeFailedItemSkipped",
                "Matrix item skipped because its earlier attempt failed and RetryFailed is off."));

            return new ExperimentResumeDecision
            {
                WorkItem = workItem,
                ShouldExecute = false,
                RuleDecisions = decisions
            };
        }

        if (workItem.Status == ExperimentMatrixWorkItemStatus.Running)
        {
            var lastActive = workItem.LastHeartbeatAt ?? workItem.StartedAt ?? workItem.CreatedAt;
            var timeout = TimeSpan.FromMinutes(Math.Max(1, config.RunningAttemptTimeoutMinutes));

            if (utcNow - lastActive > timeout)
            {
                workItem.Status = ExperimentMatrixWorkItemStatus.Pending;
                decisions.Add(Decision(
                    GenerationExperimentRuleDefinitions.ResumeStaleRunningReset,
                    "ResumeStaleRunningReset",
                    "Stale running matrix item was reset for retry."));

                return new ExperimentResumeDecision
                {
                    WorkItem = workItem,
                    ShouldExecute = true,
                    RuleDecisions = decisions
                };
            }

            decisions.Add(Decision(
                GenerationExperimentRuleDefinitions.ResumeRunningPreserved,
                "ResumeRunningPreserved",
                "Running matrix item was preserved because it has not exceeded the timeout."));

            return new ExperimentResumeDecision
            {
                WorkItem = workItem,
                ShouldExecute = false,
                RuleDecisions = decisions
            };
        }

        return new ExperimentResumeDecision
        {
            WorkItem = workItem,
            ShouldExecute = true,
            RuleDecisions = decisions
        };
    }

    private static RuleDecisionRecord Decision(
        RuleDefinition rule,
        string value,
        string notes,
        params RuleEvidenceRecord[] evidence)
    {
        return RuleDecisionFactory.CreateDecision(
            "ExperimentResume",
            value,
            rule,
            RuleConfidence.High,
            evidence,
            notes);
    }

    private static string Normalize(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? "none" : value.Trim();
    }

    /// <summary>
    /// The leading part of every work-item key in a resume group, for the LLM lane and the tool
    /// lane. It ends just before the candidate identity, so it matches all of the group's
    /// candidates for this commit and objective and no other group's ("1" never matches "10").
    /// </summary>
    public static IReadOnlyList<string> BuildResumeGroupKeyPrefixes(
        string resumeGroupId,
        string repositoryIdentity,
        string commitHash,
        TestGenerationObjective objective)
    {
        var prefix = string.Join(
            "|",
            Normalize(resumeGroupId),
            Normalize(repositoryIdentity),
            Normalize(commitHash),
            objective) + "|";
        return [prefix, $"tool|{prefix}"];
    }

    /// <summary>
    /// Identifies a candidate's shared targeted baseline. It omits the matrix values because one
    /// baseline serves every arm and tool for the candidate, and the objective because the
    /// baseline measures the unmodified workspace.
    /// </summary>
    public static string BuildCandidateBaselineKey(
        string resumeGroupId,
        string repositoryIdentity,
        string commitHash,
        CandidateMethod candidateMethod)
    {
        return string.Join(
            "|",
            Normalize(resumeGroupId),
            Normalize(repositoryIdentity),
            Normalize(commitHash),
            BuildCandidateIdentity(candidateMethod),
            "targeted-baseline");
    }

    internal static string BuildCandidateIdentity(CandidateMethod candidateMethod)
    {
        return candidateMethod.CandidateCohortMemberId.HasValue
            ? $"cohort-member:{candidateMethod.CandidateCohortMemberId.Value}"
            : $"source-member:{candidateMethod.MemberId}";
    }
}
