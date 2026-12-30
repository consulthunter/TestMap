using System.ComponentModel.DataAnnotations;

namespace TestMap.Persistence.Ef.Entities.Experiment;

/// <summary>A question to a model and its answer, or a message or a tool call of an agent.</summary>
public class AttemptStepEntity
{
    public int Id { get; set; }
    public int AttemptId { get; set; }
    public int StepOrder { get; set; }
    [MaxLength(100)] public string StepName { get; set; } = string.Empty;
    [MaxLength(50)] public string Status { get; set; } = string.Empty;
    public string? SkipReason { get; set; }

    /// <summary>Null for an agent, whose logs don't give a time for each step.</summary>
    public DateTime? StartedAt { get; set; }
    public DateTime? EndedAt { get; set; }
    public string? Prompt { get; set; }
    public string? Response { get; set; }
    public bool Success { get; set; }
    public string? ErrorMessage { get; set; }
    public int? InputTokens { get; set; }
    public int? OutputTokens { get; set; }
    [MaxLength(50)] public string UsageStatus { get; set; } = string.Empty;
    [MaxLength(200)] public string? UsageSource { get; set; }
    [MaxLength(100)] public string? UsagePolicyVersion { get; set; }
}
