using TestMap.Models.Configuration.Testing.Generation;

namespace TestMap.Models.Experiment;

/// <summary>
/// What a task was chosen to work on: a method, or a test or something else together with the method it is measured with.
/// </summary>
public class CandidateMethod
{
    public int Id { get; set; }
    public int ExperimentRunId { get; set; }

    /// <summary>What the selection found out about it. Known once the selection is saved.</summary>
    public int? CandidateInventoryId { get; set; }
    public SubjectKind SubjectKind { get; set; } = SubjectKind.Method;

    /// <summary>What a group of tests or a bug is called. Null for a method and a test, which have an id of their own.</summary>
    public string? SubjectName { get; set; }

    /// <summary>The tests of a group.</summary>
    public IReadOnlyList<int> SubjectTestMemberIds { get; set; } = [];

    /// <summary>The method under test, whose coverage and mutants are measured. 0 when there is none, as for a bug.</summary>
    public int MemberId { get; set; }

    /// <summary>The test that serves as the example of a method, or the test that was chosen itself.</summary>
    public int? ExistingTestMemberId { get; set; }

    /// <summary>The method or the test that was chosen. Null for a group and a bug, which have a name.</summary>
    public int? SubjectMemberId => SubjectKind switch
    {
        SubjectKind.Method => MemberId,
        SubjectKind.Test => ExistingTestMemberId,
        _ => null
    };
    public string MethodName { get; set; } = string.Empty;
    public string SourceCode { get; set; } = string.Empty;
    public string Signature { get; set; } = string.Empty;
    public string? ExistingTestMethodName { get; set; }

    /// <summary>The line coverage of the method, from 0 to 1. Null when it wasn't measured.</summary>
    public double? BaselineCoverage { get; set; }

    /// <summary>What the method's tests leave open. Null when the task doesn't ask for that.</summary>
    public CandidateGaps? Gaps { get; set; }

    /// <summary>The group that it counts in when a number of methods is taken from each. Null without a gap that was asked for.</summary>
    public GapGroup? GapGroup { get; set; }

    /// <summary>
    /// Why it can't be chosen, when the task already knows that from looking for candidates. Nothing more is looked up about
    /// it then. Not saved with it, but as the reason of its row in the selection.
    /// </summary>
    public string? LeftOutBecause { get; set; }
    public double ComplexityScore { get; set; }
    public double? MetricDrivenScore { get; set; }
    public double? ExpectedMetricDelta { get; set; }
    public string MetricGuardrailStatus { get; set; } = string.Empty;
    public string MetricSelectionReason { get; set; } = string.Empty;
    public CandidateTestState TestState { get; set; } = CandidateTestState.Unknown;
    public CandidateActionKind RecommendedAction { get; set; } = CandidateActionKind.None;
    public string TestStateReason { get; set; } = string.Empty;
    public DateTime SelectionTime { get; set; }

    public virtual ExperimentRun? ExperimentRun { get; set; }
    public virtual ICollection<GenerationAttempt> GenerationAttempts { get; set; } = new List<GenerationAttempt>();
}
