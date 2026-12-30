using TestMap.Models.Configuration.Testing.Generation;

namespace TestMap.Models.Experiment;

/// <summary>
/// What an experiment works on: a method for most tasks, and for others a test, a group of tests or a bug.
/// </summary>
public class CandidateMethod
{
    public int Id { get; set; }
    public int ExperimentRunId { get; set; }

    /// <summary>What the selection found out about it. Known once the selection is saved.</summary>
    public int? CandidateInventoryId { get; set; }

    /// <summary>The name of the task that chose it.</summary>
    public string Objective { get; set; } = TestGenerationObjective.TestSuiteExpansion;
    public TaskTargetKind TargetKind { get; set; } = TaskTargetKind.Method;

    /// <summary>A name that means the same in every database: the compiler's id of the method or test, or the name of the bug.</summary>
    public string TargetName { get; set; } = string.Empty;

    /// <summary>The test, or the tests of the group. Empty for a method and for a bug.</summary>
    public List<int> TargetTestMemberIds { get; set; } = [];

    /// <summary>The method, or the first test. 0 for a bug.</summary>
    public int MemberId { get; set; }
    public int? ExistingTestMemberId { get; set; }
    public string MethodName { get; set; } = string.Empty;
    public string SourceCode { get; set; } = string.Empty;
    public string Signature { get; set; } = string.Empty;
    public string? ExistingTestMethodName { get; set; }
    public double BaselineCoverage { get; set; }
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
