using TestMap.Generation.Editing;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;

namespace TestMap.Generation.Execution;

/// <summary>Puts a model's answer in the place of the group of tests that it was asked to make smaller.</summary>
public sealed class ReplaceTestGroupActionExecutor : ITestActionExecutor
{
    public TestActionExecutorMode Mode => TestActionExecutorMode.ReplaceTestGroup;

    public Task<TestActionExecutionResult> ExecuteAsync(
        CandidateMethodContext context, string generatedTest, string? generatedTestMethodName,
        TestToChange? change = null,
        CancellationToken cancellationToken = default)
    {
        var group = change?.Group ?? throw new InvalidOperationException("There is no group of tests to replace.");
        var patch = PatchReader.TryReadGroup(generatedTest) ?? new TestGroupPatch();
        var replaced = TestGroupReplacement.Apply(context, group, patch);
        var success = replaced.Problem == null;
        return Task.FromResult(new TestActionExecutionResult
        {
            Success = success,
            AppliedFilePath = success ? context.TestFilePath : null,
            AppliedTestMethodName = success ? generatedTestMethodName : null,
            ActionKind = CandidateActionKind.ImproveExistingTest,
            PatchApplicationOutcome = replaced.Outcome,
            AppliedUsingCount = replaced.AddedUsings,
            AppliedHelperCount = success ? patch.HelperMethodsToAdd?.Count ?? 0 : 0,
            ErrorMessage = replaced.Problem
        });
    }
}
