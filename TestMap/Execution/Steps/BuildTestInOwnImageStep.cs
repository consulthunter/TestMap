using TestMap.App;
using TestMap.Services.TestExecution;

namespace TestMap.Execution.Steps;

/// <summary>
/// The baseline of <c>collect-tests</c>, in the repository's own image. <c>experiment</c> has
/// <see cref="BuildTestForExperimentStep"/>, and <c>generate-tests</c> uses <see cref="BuildTestStep"/> and the shared image.
/// </summary>
public class BuildTestInOwnImageStep(IBuildTestService buildTestService) : IPipelineStep
{
    public async Task ExecuteAsync(ProjectContext? context = null)
    {
        var solutions = context?.Project.Solutions.Select(x => x.FilePath) ?? [];
        await buildTestService.BuildTestAsync(
            BuildTestRunRequest.CreateBaseline(solutions, useRepositoryImage: true));
    }
}
