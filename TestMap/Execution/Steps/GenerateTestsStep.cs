using TestMap.App;
using TestMap.Services.TestExecution;
using TestMap.Services.TestGeneration;

namespace TestMap.Execution.Steps;

public class GenerateTestsStep(IGenerateTestService generateTestService, BuildTestService buildTestService, ProjectContext project)
    : IPipelineStep
{
    public async Task ExecuteAsync(ProjectContext? context = null)
    {
        try
        {
            buildTestService.RequireImage();
            await generateTestService.GenerateTestAsync();
        }
        catch (InvalidOperationException problem)
        {
            // The pipeline only names the kind of an error, and this one says what to do.
            project.Logger.Error("{Problem}", problem.Message);
            throw;
        }
        finally
        {
            await buildTestService.ReleaseImageAsync();
        }
    }
}
