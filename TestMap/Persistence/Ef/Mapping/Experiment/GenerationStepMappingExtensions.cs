using TestMap.Models.Experiment;
using TestMap.Persistence.Ef.Entities.Experiment;

namespace TestMap.Persistence.Ef.Mapping.Experiment;

public static class GenerationStepMappingExtensions
{
    public static GenerationStep ToDomain(this GenerationStepEntity entity)
    {
        return new GenerationStep
        {
            Id = entity.Id,
            GenerationAttemptId = entity.GenerationAttemptId,
            StepType = Enum.TryParse<GenerationStepType>(entity.StepName, true, out var stepType)
                ? stepType
                : GenerationStepType.Scenario,
            Status = Enum.TryParse<GenerationStepStatus>(entity.Status, true, out var status)
                ? status
                : GenerationStepStatus.Executed,
            SkipReason = EmptyToNull(entity.SkipReason),
            Prompt = entity.Prompt ?? string.Empty,
            Response = entity.Response ?? string.Empty,
            TokenCount = entity.TokensUsed,
            DurationSeconds = entity.EndTime.HasValue ? (entity.EndTime.Value - entity.StartTime).TotalSeconds : 0,
            StartedAt = entity.StartTime,
            CompletedAt = entity.EndTime,
            Success = entity.Success,
            ErrorMessage = entity.ErrorMessage,
            InputTokens = entity.InputTokens,
            OutputTokens = entity.OutputTokens,
            UsageStatus = entity.UsageStatus,
            UsageSource = EmptyToNull(entity.UsageSource),
            UsagePolicyVersion = EmptyToNull(entity.UsagePolicyVersion)
        };
    }

    public static GenerationStepEntity ToEntity(this GenerationStep step)
    {
        var start = step.StartedAt == default ? DateTime.UtcNow : step.StartedAt;
        var end = step.CompletedAt ?? (step.DurationSeconds > 0 ? start.AddSeconds(step.DurationSeconds) : start);
        return new GenerationStepEntity
        {
            Id = step.Id,
            GenerationAttemptId = step.GenerationAttemptId,
            StepName = step.StepType.ToString(),
            Status = step.Status.ToString(),
            SkipReason = step.SkipReason ?? string.Empty,
            StepOrder = (int)step.StepType,
            StartTime = start,
            EndTime = end,
            Prompt = step.Prompt,
            Response = step.Response,
            TokensUsed = step.TokenCount,
            Success = step.Success,
            ErrorMessage = step.ErrorMessage ?? string.Empty,
            InputTokens = step.InputTokens,
            OutputTokens = step.OutputTokens,
            UsageStatus = step.UsageStatus,
            UsageSource = step.UsageSource,
            UsagePolicyVersion = step.UsagePolicyVersion
        };
    }

    private static string? EmptyToNull(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }
}
