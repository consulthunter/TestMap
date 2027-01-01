using TestMap.Models.Configuration;
using TestMap.Models.Experiment;

namespace TestMap.Services.Experiment.Execution;

public interface IExperimentOrchestrationService
{
    Task<ExperimentRun> RunExperimentAsync(
        ExperimentConfig config,
        CancellationToken cancellationToken = default);
}
