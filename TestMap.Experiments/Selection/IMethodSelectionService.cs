using TestMap.Generation;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Services.StaticAnalysis;

namespace TestMap.Experiments.Selection;

/// <summary>
/// Chooses what a task works on: methods, or tests or something else with the method they are measured with.
/// </summary>
public interface IMethodSelectionService
{
    /// <summary>
    /// Asks the task for everything it could work on, saves what is known about each, and draws from those.
    /// </summary>
    /// <param name="config">The task, the settings for choosing, and how many to take</param>
    /// <param name="onlyEligible">Whether to take only those that the task calls eligible, as an experiment does.</param>
    /// <param name="experimentRunId">
    /// The experiment that chooses, which keeps the selection. Null for a selection of no experiment, which the next one
    /// like it replaces.
    /// </param>
    /// <param name="onlyThese">
    /// Takes exactly these in this order, instead of choosing. One that can't be taken stops the run, with the
    /// reason for each.
    /// </param>
    /// <param name="cancellationToken">Cancellation token</param>
    Task<List<CandidateMethod>> SelectCandidateMethodsAsync(
        ExperimentConfig config,
        bool onlyEligible = false,
        int? experimentRunId = null,
        IReadOnlyList<ListedCandidate>? onlyThese = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the context of a candidate method from the repository's own baseline evidence. Tests,
    /// coverage and mutants recorded by generation attempts are never included.
    /// </summary>
    /// <param name="memberId">Database ID of the member</param>
    /// <param name="baselineRecordedBefore">
    /// Ignores repository baselines recorded after this time (UTC). A resumed run passes the start
    /// of its group's first run, so every arm is prompted from the same baseline. Null uses the
    /// latest baseline.
    /// </param>
    /// <param name="testMemberId">
    /// The test that was chosen, when the task works on tests. It is then the example, and not the one that fits the
    /// method best.
    /// </param>
    /// <param name="cancellationToken">Cancellation token</param>
    Task<CandidateMethodContext?> GetMethodContextAsync(
        int memberId,
        DateTime? baselineRecordedBefore = null,
        int? testMemberId = null,
        CancellationToken cancellationToken = default);
}
