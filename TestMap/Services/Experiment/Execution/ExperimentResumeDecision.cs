using TestMap.Models.Experiment;

namespace TestMap.Services.Experiment.Execution;

public sealed class ExperimentResumeDecision
{
    public required ExperimentMatrixWorkItem WorkItem { get; init; }
    public bool ShouldExecute { get; init; }

    /// <summary>Why the item is skipped or taken up again. Empty for an item that simply runs.</summary>
    public string Reason { get; init; } = string.Empty;
}
