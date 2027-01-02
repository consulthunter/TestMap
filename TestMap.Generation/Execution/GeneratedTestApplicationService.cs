using TestMap.Models.Configuration.Testing.Generation;

namespace TestMap.Generation.Execution;

public sealed class GeneratedTestApplicationService : IGeneratedTestApplicationService
{
    private readonly IReadOnlyDictionary<TestActionExecutorMode, ITestActionExecutor> _executors;

    public GeneratedTestApplicationService(IEnumerable<ITestActionExecutor> executors)
    {
        _executors = executors.ToDictionary(x => x.Mode);
    }

    public async Task<GeneratedTestApplicationResult> ApplyAsync(
        CandidateMethodContext context,
        string generatedTest,
        string testMethodName,
        TestActionExecutorMode mode,
        TestToChange? change = null,
        CancellationToken cancellationToken = default)
    {
        if (!_executors.TryGetValue(mode, out var executor))
            throw new InvalidOperationException($"No test action executor is registered for '{mode}'.");

        var result = await executor.ExecuteAsync(
            context,
            generatedTest,
            testMethodName,
            change,
            cancellationToken);

        return new GeneratedTestApplicationResult
        {
            Success = result.Success,
            AppliedFilePath = result.AppliedFilePath,
            AppliedTestMethodName = result.AppliedTestMethodName,
            ActionKind = result.ActionKind,
            ErrorMessage = result.ErrorMessage,
            PatchApplicationOutcome = result.PatchApplicationOutcome,
            AppliedUsingCount = result.AppliedUsingCount,
            AppliedHelperCount = result.AppliedHelperCount
        };
    }
}
