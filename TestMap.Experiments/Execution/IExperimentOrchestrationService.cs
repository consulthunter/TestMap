using TestMap.Models.Configuration;
using TestMap.Models.Experiment;

namespace TestMap.Experiments.Execution;

public interface IExperimentOrchestrationService
{
    Task<ExperimentRun> RunExperimentAsync(
        ExperimentConfig config,
        CancellationToken cancellationToken = default);
}
