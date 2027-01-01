using TestMap.Models.Experiment;

namespace TestMap.Services.Experiment.Reporting;

public interface IExperimentResultsWriter
{
    Task WriteAsync(
        ExperimentRun experimentRun,
        IReadOnlyList<ExperimentResultFileRow> rows,
        CancellationToken cancellationToken = default);

    /// <summary>Adds a row to the files of this repository.</summary>
    Task AppendAsync(
        ExperimentRun experimentRun,
        ExperimentResultFileRow row,
        CancellationToken cancellationToken = default);

    /// <summary>Adds the rows of this repository, and those that a stopped run left behind, to the results file.</summary>
    Task JoinAsync(ExperimentRun experimentRun, CancellationToken cancellationToken = default);
}
