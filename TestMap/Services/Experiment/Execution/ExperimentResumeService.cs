using System.Text.Json;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;

namespace TestMap.Services.Experiment.Execution;

public sealed class ExperimentResumeService : IExperimentResumeService
{
    public string BuildStableKey(
        string resumeGroupId,
        string repositoryIdentity,
        string commitHash,
        string objective,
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
        string objective,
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
            EffectiveProfileJson = matrixItem.EffectiveProfile?.ToStableJson(),
            CreatedAt = DateTime.UtcNow
        };
    }

    public ExperimentResumeDecision Evaluate(
        ExperimentMatrixWorkItem workItem,
        ExperimentResumeConfig config,
        DateTime utcNow)
    {
        if (!config.Enabled)
        {
            return new ExperimentResumeDecision
            {
                WorkItem = workItem,
                ShouldExecute = true
            };
        }

        if (workItem.Status == ExperimentMatrixWorkItemStatus.Completed)
        {
            return new ExperimentResumeDecision
            {
                WorkItem = workItem,
                ShouldExecute = false,
                Reason = "Matrix item skipped because a completed result already exists."
            };
        }

        if (workItem.Status == ExperimentMatrixWorkItemStatus.Failed && !config.RetryFailed)
        {
            return new ExperimentResumeDecision
            {
                WorkItem = workItem,
                ShouldExecute = false,
                Reason = "Matrix item skipped because its earlier attempt failed and RetryFailed is off."
            };
        }

        if (workItem.Status == ExperimentMatrixWorkItemStatus.Running)
        {
            var lastActive = workItem.LastHeartbeatAt ?? workItem.StartedAt ?? workItem.CreatedAt;
            var timeout = TimeSpan.FromMinutes(Math.Max(1, config.RunningAttemptTimeoutMinutes));

            if (utcNow - lastActive > timeout)
            {
                workItem.Status = ExperimentMatrixWorkItemStatus.Pending;
                return new ExperimentResumeDecision
                {
                    WorkItem = workItem,
                    ShouldExecute = true,
                    Reason = "Stale running matrix item was reset for retry."
                };
            }

            return new ExperimentResumeDecision
            {
                WorkItem = workItem,
                ShouldExecute = false,
                Reason = "Running matrix item was preserved because it has not exceeded the timeout."
            };
        }

        return new ExperimentResumeDecision
        {
            WorkItem = workItem,
            ShouldExecute = true
        };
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
        string objective)
    {
        var prefix = string.Join(
            "|",
            Normalize(resumeGroupId),
            Normalize(repositoryIdentity),
            Normalize(commitHash),
            objective) + "|";
        return [prefix, $"tool|{prefix}"];
    }

    /// <summary>The same for every task that the group had. Only the objective comes between it and the candidate.</summary>
    public static IReadOnlyList<string> BuildResumeGroupKeyPrefixes(
        string resumeGroupId, string repositoryIdentity, string commitHash)
    {
        var prefix = BuildCandidateBaselineKeyPrefix(resumeGroupId, repositoryIdentity, commitHash);
        return [prefix, $"tool|{prefix}"];
    }

    /// <summary>
    /// Identifies a candidate's shared targeted baseline. It omits the matrix values because one
    /// baseline serves every arm and tool for the candidate, and the objective because the
    /// baseline measures the unmodified workspace. It ends in what the baseline was measured with.
    /// </summary>
    public static string BuildCandidateBaselineKey(
        string resumeGroupId,
        string repositoryIdentity,
        string commitHash,
        CandidateMethod candidateMethod,
        string measuredWith)
    {
        return BuildCandidateBaselineKeyPrefix(resumeGroupId, repositoryIdentity, commitHash) +
               BuildCandidateIdentity(candidateMethod) +
               BuildCandidateBaselineKeySuffix(measuredWith);
    }

    /// <summary>The start of the keys of all candidate baselines of a resume group, for this commit.</summary>
    public static string BuildCandidateBaselineKeyPrefix(
        string resumeGroupId, string repositoryIdentity, string commitHash)
    {
        return string.Join("|", Normalize(resumeGroupId), Normalize(repositoryIdentity), Normalize(commitHash)) + "|";
    }

    /// <summary>The end of the keys of all candidate baselines that were measured with the same things.</summary>
    public static string BuildCandidateBaselineKeySuffix(string measuredWith)
    {
        return $"|targeted-baseline|{measuredWith}";
    }

    internal static string BuildCandidateIdentity(CandidateMethod candidateMethod)
    {
        return candidateMethod.TargetKind == TaskTargetKind.Method
            ? $"source-member:{candidateMethod.MemberId}"
            : $"{candidateMethod.TargetKind}:{candidateMethod.TargetName}";
    }
}
