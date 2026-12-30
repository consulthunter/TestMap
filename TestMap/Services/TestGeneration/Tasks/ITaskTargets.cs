using TestMap.Models.Configuration;
using TestMap.Models.Experiment;
using TestMap.Services.TestGeneration.TargetSelection;

namespace TestMap.Services.TestGeneration.Tasks;

/// <summary>Finds what a task works on. Each task has one, and what runs the attempts knows nothing else about it.</summary>
public interface ITaskTargets
{
    /// <summary>The name of the task.</summary>
    string Task { get; }

    /// <summary>Chooses targets, and saves everything that it looked at with the reasons.</summary>
    Task<List<CandidateMethod>> ChooseAsync(TargetChoice choice, CancellationToken cancellationToken = default);

    /// <summary>What a generator is told about a target, from what the repository's own tests showed.</summary>
    /// <param name="baselineRecordedBefore">Ignores baselines recorded after this time (UTC). Null uses the latest one.</param>
    Task<CandidateMethodContext?> DescribeAsync(
        CandidateMethod target, DateTime? baselineRecordedBefore = null, CancellationToken cancellationToken = default);
}

/// <param name="ExperimentRunId">The experiment that chooses. Null for <c>generate-tests</c>.</param>
/// <param name="OnlyThese">Takes exactly these in this order, instead of choosing.</param>
public sealed record TargetChoice(
    ExperimentConfig Config, int? ExperimentRunId = null, IReadOnlyList<ListedMethod>? OnlyThese = null);

/// <summary>Methods to add tests for.</summary>
public sealed class AddTestsTargets(IMethodSelectionService methods) : ITaskTargets
{
    public string Task => AddTestsTask.Definition.Name;

    public Task<List<CandidateMethod>> ChooseAsync(TargetChoice choice, CancellationToken cancellationToken = default)
    {
        // An experiment compares with a test that passed before. generate-tests also helps a method that has none.
        return methods.SelectCandidateMethodsAsync(
            choice.Config, choice.ExperimentRunId.HasValue, choice.ExperimentRunId, choice.OnlyThese, cancellationToken);
    }

    public Task<CandidateMethodContext?> DescribeAsync(
        CandidateMethod target, DateTime? baselineRecordedBefore = null, CancellationToken cancellationToken = default)
    {
        return methods.GetMethodContextAsync(target.MemberId, baselineRecordedBefore, cancellationToken);
    }
}
