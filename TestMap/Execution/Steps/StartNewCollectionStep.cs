using TestMap.App;
using TestMap.Services.TestExecution.Collection;

namespace TestMap.Execution.Steps;

/// <summary><c>collect-tests</c> collects into a new database, so that nothing of an earlier run is in it.</summary>
public class StartNewCollectionStep(CollectedDatabaseService collected) : IPipelineStep
{
    public Task ExecuteAsync(ProjectContext? context = null)
    {
        return collected.StartNewAsync();
    }
}
