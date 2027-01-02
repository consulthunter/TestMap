using TestMap.Experiments.Selection;
using TestMap.Generation;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef;
using TestMap.Services.TestExecution.Images;

namespace TestMap.Experiments.Tasks;

/// <summary>
/// What models and agents are asked to do: what it works on, what makes one of those eligible, what an attempt may change,
/// and when it succeeded. A config only picks a task by its name, so that success means the same in every study.
/// </summary>
/// <remarks>
/// The code that runs experiments knows no task by name. To add one, write a class like <see cref="AddTestsTask"/> and
/// list it in <see cref="TaskCatalog.BuiltIn"/>. Docs/reference/rules.md is written from it.
/// </remarks>
public interface ITaskDefinition
{
    /// <summary>The name in a config, in the database and in the result files.</summary>
    string Name { get; }

    /// <summary>
    /// Goes up when the task finds, allows or judges something differently. It is saved with an experiment, and one that
    /// was started with another version can't go on.
    /// </summary>
    int Version { get; }

    /// <summary>The texts for the page of rules.</summary>
    TaskDescription Description { get; }

    /// <summary>
    /// What it chooses. The database has a place for each kind, but an experiment measures a method, so for now it can only
    /// work on a method, or on one or several tests of it.
    /// </summary>
    SubjectKind WorksOn { get; }

    /// <summary>Whether <c>generate-tests</c> refuses it, because it only makes sense when attempts are compared.</summary>
    bool OnlyInExperiments { get; }

    /// <summary>The settings for choosing candidates that mean something for this task. A config that names another one is refused.</summary>
    IReadOnlySet<CandidateSetting> CandidateSettings { get; }

    TaskChanges MayChange { get; }

    /// <summary>
    /// Finds everything that the task could work on, best first. For each of them the caller adds what is known about it,
    /// asks <see cref="IneligibilityReason"/>, and draws from the rest. A test needs the method it is measured with, in
    /// <see cref="CandidateMethod.MemberId"/>. What can be ruled out here already gets its reason in
    /// <see cref="CandidateMethod.LeftOutBecause"/>, so that the selection has it too.
    /// </summary>
    Task<IReadOnlyList<CandidateMethod>> FindCandidatesAsync(
        CandidateSearch search, CancellationToken cancellationToken = default);

    /// <summary>Why something that a saved list names, and that is in the code, wasn't found by <see cref="FindCandidatesAsync"/>.</summary>
    string NotFoundReason { get; }

    /// <returns>Why an experiment can't choose this one, or an empty text when it can.</returns>
    string IneligibilityReason(CandidateFacts candidate);

    /// <summary>
    /// For a task that has existing tests changed: which ones they are, and what is wrong with them. Each patch is then checked for
    /// the conditions in <see cref="Measurement.TestChangeChecks"/>.
    /// </summary>
    /// <returns>Null for a task that only adds tests.</returns>
    Task<TestChange?> DescribeChangeAsync(
        ExperimentConfig config, TestMapDbContext database, KnownFlakyTests flaky, CandidateMethod candidate,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult<TestChange?>(null);
    }

    /// <summary>Decides what an attempt counts as, the same way for models and agents.</summary>
    TaskVerdict Judge(AttemptEvidence attempt);

    /// <returns>Why <c>generate-tests</c> throws an attempt away, or null when it keeps it.</returns>
    string? RejectionReason(AttemptEvidence attempt, TestAcceptanceConfig config);
}

/// <param name="Summary">What it asks for, in one sentence.</param>
/// <param name="Candidates">What can be chosen.</param>
/// <param name="Changes">What an attempt may change.</param>
/// <param name="Success">When it succeeded.</param>
public sealed record TaskDescription(string Summary, string Candidates, string Changes, string Success);

/// <summary>What a task needs to look for candidates.</summary>
/// <param name="Methods">Finds methods of production code by what their tests leave open.</param>
/// <param name="Flaky">The tests that are known to be flaky. Only loaded for a task that works on tests.</param>
public sealed record CandidateSearch(
    ExperimentConfig Config, TestMapDbContext Database, CandidateMethodSelector Methods, KnownFlakyTests Flaky);

/// <summary>What the repository's own tests showed about a candidate.</summary>
/// <param name="BaselineRunId">The run that showed it. Empty when they haven't been run.</param>
/// <param name="ExistingTestOutcome">How its existing test ended there. Empty when it isn't in the results.</param>
/// <param name="Gaps">What the config asks for.</param>
/// <param name="FirstTestProblem">For a method without a test, why there is no place for one. Empty when there is.</param>
/// <param name="ExistingTestIsFlaky">Only known when the task works on tests.</param>
public sealed record CandidateFacts(
    CandidateMethod Candidate,
    string BaselineRunId,
    string ExistingTestOutcome,
    GapSelectionConfig Gaps,
    string FirstTestProblem = "",
    bool ExistingTestIsFlaky = false)
{
    public bool HasExistingTest => Candidate.ExistingTestMemberId.HasValue;
}

/// <summary>What was measured of an attempt, whoever made it.</summary>
public sealed record AttemptEvidence
{
    public required bool Compiled { get; init; }
    public required bool TestsRan { get; init; }
    public required bool AllTestsPassed { get; init; }

    /// <summary>The change of the method's line coverage, from 0 to 1. Null when it wasn't measured on both sides.</summary>
    public double? CoverageChange { get; init; }

    /// <summary>The change of the mutation score, in percentage points. Null when it wasn't measured on both sides.</summary>
    public double? MutationScoreChange { get; init; }

    /// <summary>Whether coverage went up by more than noise.</summary>
    public bool CoverageImproved { get; init; }

    /// <summary>Whether the mutation score went up by more than noise.</summary>
    public bool MutationScoreImproved { get; init; }

    /// <summary>Whether at least one of the two could be compared.</summary>
    public bool Measured { get; init; }

    /// <summary>For a task that has a test changed, what the change had to keep and what it had to do. Empty otherwise.</summary>
    public IReadOnlyList<AttemptCheck> Checks { get; init; } = [];
}

/// <param name="Outcome">
/// The label for the results. "Evidence positive" means that the attempt did what the task asks for, whatever that is.
/// </param>
/// <param name="Reason">The same in words.</param>
public sealed record TaskVerdict(GeneratedTestClassification Outcome, string Reason)
{
    public bool Succeeded => Outcome == GeneratedTestClassification.ValidatedEvidencePositive;
}
