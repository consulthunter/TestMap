using TestMap.Models.Code;
using TestMap.Models.Experiment;
using TestMap.Models.Testing;
using TestMap.Services.Experiment.Execution;
using TestMap.Services.StaticAnalysis.Assertions;
using TestMap.Services.Tasks;
using TestMap.Services.TestGeneration.TargetSelection;

namespace TestMap.Services.Measurement;

/// <summary>Code that is in the checkout now, and what it is compared with. Who wrote it makes no difference.</summary>
public sealed record PatchToMeasure
{
    public required ITaskDefinition Task { get; init; }
    public required CandidateMethodContext Candidate { get; init; }

    /// <summary>What the patch adds to the code graph is saved under this. It changes nothing about the measurement.</summary>
    public required MemberAnalysisOrigin Origin { get; init; }

    /// <summary>The run of the same tests without the patch.</summary>
    public required int? BaselineTestRunId { get; init; }

    public int? ExperimentRunId { get; init; }
}

/// <summary>A test that the patch added.</summary>
/// <param name="Assertions">Null when the analysis found none to count.</param>
public sealed record PatchTest(int MemberId, string Name, TestAssertions? Assertions);

/// <summary>What one function found out about a patch. Both lanes save this, and write it to the results.</summary>
public sealed record PatchMeasurement
{
    /// <summary>The tests that are new in the checkout, also when they don't compile or don't pass.</summary>
    public IReadOnlyList<PatchTest> Tests { get; init; } = [];

    /// <summary>Null when TestMap or Docker failed before the build ended.</summary>
    public required bool? Compiled { get; init; }

    public bool TestsRan { get; init; }

    /// <summary>The rule is <c>passed</c>.</summary>
    public bool Passed { get; init; }

    public AttemptMetricComparison Metrics { get; init; } = AttemptMetricComparison.NotMeasured;
    public TestFailureKind FailureKind { get; init; } = TestFailureKind.None;
    public string? FailureStage { get; init; }
    public string? FailureCategory { get; init; }
    public string? FailureSummary { get; init; }

    /// <summary>What the build or the tests said.</summary>
    public string? Errors { get; init; }

    /// <summary>The errors of the compiler as JSON, when there are any.</summary>
    public string? StructuredErrors { get; init; }

    public TestRunModel? Run { get; init; }
    public int? TestRunId => Run is { DbId: > 0 } ? Run.DbId : null;

    public AttemptEvidence Evidence
    {
        get
        {
            var impact = EvaluationImpactPolicy.Evaluate(Passed, Metrics.CoverageDelta, Metrics.MutationScoreDelta);
            return new AttemptEvidence
            {
                Compiled = Compiled == true,
                TestsRan = TestsRan,
                AllTestsPassed = Passed,
                CoverageChange = Metrics.CoverageDelta,
                MutationScoreChange = Metrics.MutationScoreDelta,
                CoverageImproved = impact.CoverageImproved,
                MutationScoreImproved = impact.MutationImproved,
                Measured = impact.ImpactEvaluable
            };
        }
    }
}
