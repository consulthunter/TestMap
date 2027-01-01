using TestMap.App;
using TestMap.Services.TestExecution;

namespace TestMap.Execution.Steps;

/// <summary>
/// The baseline of <c>generate-tests</c>, in the repository's own image, which then stays for the attempts. An image is only built
/// when the repository's tests run in it, so without a test project everything uses the shared one.
/// </summary>
public class BuildTestForGenerationStep(IBuildTestService buildTestService) : IPipelineStep
{
    public async Task ExecuteAsync(ProjectContext? context = null)
    {
        var solutions = context?.Project.Solutions.Select(x => x.FilePath) ?? [];
        var hasTests = context?.Project.Projects.Any(x => x.BuildMetadata.IsTestProject) == true;
        await buildTestService.BuildTestAsync(
            BuildTestRunRequest.CreateBaseline(solutions, useRepositoryImage: hasTests, isForExperiment: hasTests));
    }
}
