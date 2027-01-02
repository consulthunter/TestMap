using TestMap.Generation.Editing;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Models.Generation;

namespace TestMap.Generation.Execution;

/// <summary>Puts a model's answer in the place of the test that it was asked to change.</summary>
public sealed class ReplaceTestActionExecutor : ITestActionExecutor
{
    public TestActionExecutorMode Mode => TestActionExecutorMode.ReplaceTest;

    public Task<TestActionExecutionResult> ExecuteAsync(
        CandidateMethodContext context, string generatedTest, string? generatedTestMethodName,
        TestToChange? change = null,
        CancellationToken cancellationToken = default)
    {
        var patch = PatchReader.TryRead(generatedTest) ?? new BasicExtensionPatch { TestMethod = generatedTest };
        var replaced = TestReplacement.Apply(context, generatedTestMethodName ?? string.Empty, patch);
        var success = replaced.Problem == null;
        return Task.FromResult(new TestActionExecutionResult
        {
            Success = success,
            AppliedFilePath = success ? context.TestFilePath : null,
            AppliedTestMethodName = success ? generatedTestMethodName : null,
            ActionKind = CandidateActionKind.ImproveExistingTest,
            PatchApplicationOutcome = replaced.Outcome,
            AppliedUsingCount = replaced.AddedUsings,
            AppliedHelperCount = success ? patch.HelperMethodsToAdd.Count : 0,
            ErrorMessage = replaced.Problem
        });
    }
}
