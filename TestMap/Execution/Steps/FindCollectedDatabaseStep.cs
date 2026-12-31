using TestMap.App;
using TestMap.Services.TestExecution.Collection;

namespace TestMap.Execution.Steps;

/// <summary>
/// Gives <c>experiment</c> a copy of what is already collected. The steps after it then have nothing to analyze or to run. It
/// needs the solutions and projects, because the environment that is decided from them is part of the question.
/// </summary>
public class FindCollectedDatabaseStep(CollectedDatabaseService collected) : IPipelineStep
{
    public Task ExecuteAsync(ProjectContext? context = null)
    {
        return collected.FindOrStartNewAsync();
    }
}
