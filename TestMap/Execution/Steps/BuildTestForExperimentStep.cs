using TestMap.App;
using TestMap.Services.TestExecution;

namespace TestMap.Execution.Steps;

/// <summary>
/// The baseline of <c>experiment</c>: the results that are already collected when they still stand, otherwise a new run in
/// the repository's own image. The image then stays for the attempts.
/// </summary>
public class BuildTestForExperimentStep(IBuildTestService buildTestService) : IPipelineStep
{
    public async Task ExecuteAsync(ProjectContext? context = null)
    {
        var solutions = context?.Project.Solutions.Select(x => x.FilePath) ?? [];
        await buildTestService.BuildTestAsync(
            BuildTestRunRequest.CreateBaseline(solutions, useRepositoryImage: true, isForExperiment: true));
    }
}
