using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;

namespace TestMap.Generation;

/// <summary>
/// The generator: it gets a task, and gives back patches, each with what it used and a log. Whoever gives the task chose what
/// to work on, and measures, sorts and saves what comes back. The generator knows nothing of that, and has no database.
/// </summary>
/// <typeparam name="TPatch">What is on record beside the patch, which isn't the same for a model and an agent.</typeparam>
public interface IPatchWriter<out TPatch> where TPatch : WrittenPatch
{
    /// <summary>Writes patches one after the other, as many as the budget has, and gives each to <paramref name="trial"/>.</summary>
    Task WriteAsync(PatchTask task, IPatchTrial<TPatch> trial, CancellationToken cancellationToken = default);
}

/// <summary>What tries the patches. One that takes any <see cref="WrittenPatch"/> can be given to every generator.</summary>
public interface IPatchTrial<in TPatch> where TPatch : WrittenPatch
{
    /// <summary>Called before a model or an agent is asked. The checkout has to be as the task describes it.</summary>
    Task<PatchPlace> StartAsync(PatchAttempt attempt, CancellationToken cancellationToken);

    /// <summary>
    /// Called with the patch in the checkout, or with the reason why there is none. Afterwards the checkout is clean again.
    /// </summary>
    Task<PatchFeedback> TryAsync(TPatch patch, CancellationToken cancellationToken);
}

/// <param name="Candidate">The method, the place for its tests, and what is known about it.</param>
/// <param name="Chosen">What was chosen: the same method, or a test or something else that is measured with it.</param>
/// <param name="ToChange">The test that has to be changed. Null when the task adds to what is there.</param>
public sealed record PatchTask(
    string Name, CandidateMethodContext Candidate, CandidateMethod Chosen, TaskChanges MayChange, TestToChange? ToChange = null);

/// <summary>An existing test that a task has changed.</summary>
/// <param name="Name">Its method. It has to have the same name afterwards.</param>
/// <param name="Code">As it is before the attempt, with its attributes.</param>
/// <param name="Problem">What is wrong with it, as it stands in the prompts of models and agents.</param>
/// <param name="Group">
/// Set when it isn't one test but several of one class, that can become fewer. The name is then that of the group, and the
/// code that of all of them.
/// </param>
public sealed record TestToChange(string Name, string Code, string Problem, IReadOnlyList<GroupedTest>? Group = null);

/// <param name="Line">Where it starts in the file, from 0. Overloads share a name.</param>
/// <param name="CanGo">Whether the others of the group make it redundant.</param>
public sealed record GroupedTest(string Name, int Line, string Code, bool CanGo);

/// <summary>What an attempt may change, in the form that each kind of attempt needs.</summary>
/// <param name="Executor">How a model's answer gets into the code.</param>
/// <param name="Approaches">How a model can be prompted for it.</param>
/// <param name="Instruction">The sentence of an agent's prompt that says what to do.</param>
/// <param name="Limits">The one that says what to leave alone.</param>
/// <param name="Constraints">
/// The same as a list, for the agent's task card, and for the prompt of a model that changes a test.
/// </param>
public sealed record TaskChanges(
    TestActionExecutorMode Executor,
    IReadOnlySet<TestGenerationApproach> Approaches,
    string Instruction,
    string Limits,
    IReadOnlyList<string> Constraints);

/// <param name="Number">From 1 up, in the order in which they are written.</param>
/// <param name="RepairOf">The number of the attempt that this one repairs. Null when it starts anew.</param>
public sealed record PatchAttempt(int Number, int? RepairOf = null);

/// <summary>What an attempt is called, and where its log goes. A model's log comes back with the patch and needs neither.</summary>
public sealed record PatchPlace(string AttemptId = "", string LogFolder = "");

/// <summary>A patch, whoever wrote it.</summary>
public abstract record WrittenPatch
{
    public required PatchAttempt Attempt { get; init; }

    /// <summary>Why there is nothing to measure. Null when there is a patch in the checkout.</summary>
    public PatchProblem? Problem { get; init; }

    public TokenUse Tokens { get; init; } = TokenUse.Unknown;

    /// <summary>How long the model or the agent worked.</summary>
    public TimeSpan WritingTime { get; init; }
}

/// <summary>Why a patch can't be measured, in the words that a measurement uses for a failure.</summary>
/// <param name="Errors">What a repair is told. Null when the summary says it all.</param>
public sealed record PatchProblem(
    TestFailureKind Kind, string Stage, string Category, string? Summary, string? Errors = null);

/// <summary>What was used, and how well that is known. See <see cref="TokenUsageVocabulary"/>.</summary>
public sealed record TokenUse(int? Input, int? Output, string Status, string? Source, string? PolicyVersion)
{
    public static TokenUse Unknown { get; } =
        new(null, null, TokenUsageVocabulary.Missing, null, TokenUsageVocabulary.Policy);
}

/// <summary>
/// What a generator hears about its patch. Without <see cref="Scores"/>, that is only what the build and the tests said, which an
/// agent can find out by itself.
/// </summary>
public sealed record PatchFeedback
{
    /// <summary>Every test passed.</summary>
    public required bool Passed { get; init; }

    public required RepairReason Reason { get; init; }
    public TestFailureKind FailureKind { get; init; } = TestFailureKind.None;
    public string? Errors { get; init; }
    public string? Summary { get; init; }

    /// <summary>The errors of the compiler as JSON, when there are any.</summary>
    public string? StructuredErrors { get; init; }

    /// <summary>Null when the generator isn't told. The rule is <c>repair</c>.</summary>
    public PatchScores? Scores { get; init; }

    /// <summary>Whether nobody wants another attempt.</summary>
    public bool Enough { get; init; }
}

/// <param name="Improved">Whether one of them got better by more than noise, or for a task with conditions, whether all held.</param>
/// <param name="Unmet">The conditions that didn't hold, in words. Null when the task has none.</param>
public sealed record PatchScores(
    double? CoverageBefore, double? CoverageAfter, double? MutationScoreBefore, double? MutationScoreAfter, bool Improved,
    IReadOnlyList<string>? Unmet = null);
