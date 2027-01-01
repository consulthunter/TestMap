using TestMap.Models.Experiment;
using TestMap.Services.ModelCalls;

namespace TestMap.Services.TestGeneration;

/// <summary>The tokens of one step, with those of every try: what the model server said, and an estimate when it didn't.</summary>
internal sealed record StepTokens(int? Input, int? Output, string Status, string Source)
{
    public int? Total => TokenUsageVocabulary.IsComplete(Status) ? TokenUsageVocabulary.DeriveTotal(Input, Output) : null;

    /// <param name="input">The estimate for the prompts that were sent.</param>
    /// <param name="output">The estimate for the answers that came. Null when none did.</param>
    /// <param name="isComplete">False after a try that failed, since nobody knows what that one took.</param>
    public static StepTokens From(ModelUsageCounter counter, int input, int? output, bool isComplete)
    {
        return counter.Total is { } said
            ? new StepTokens(
                checked((int)said.Input), checked((int)said.Output),
                isComplete ? TokenUsageVocabulary.CompleteReported : TokenUsageVocabulary.Partial, TokenUsageVocabulary.ModelAnswers)
            : new StepTokens(
                input, output,
                isComplete ? TokenUsageVocabulary.CompleteEstimated : TokenUsageVocabulary.Partial,
                TokenUsageVocabulary.Cl100kLocalEstimate);
    }
}
