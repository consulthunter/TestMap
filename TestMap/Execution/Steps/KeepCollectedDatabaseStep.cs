using TestMap.App;
using TestMap.Services.TestExecution.Collection;

namespace TestMap.Execution.Steps;

/// <summary>Saves a copy of a complete collection, before anything about a study is in the database.</summary>
public class KeepCollectedDatabaseStep(CollectedDatabaseService collected) : IPipelineStep
{
    public Task ExecuteAsync(ProjectContext? context = null)
    {
        return collected.KeepAsync();
    }
}
