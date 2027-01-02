using TestMap.Experiments.Execution;
using TestMap.Experiments.Selection;
using TestMap.Experiments.Tasks;
using TestMap.Generation;
using TestMap.Models.Code;
using TestMap.Models.Experiment;
using TestMap.Models.Testing;
using TestMap.Services.StaticAnalysis.Assertions;

namespace TestMap.Experiments.Measurement;

/// <summary>Code that is in the checkout now, and what it is compared with. Who wrote it makes no difference.</summary>
public sealed record PatchToMeasure
{
    public required CandidateMethodContext Candidate { get; init; }

    /// <summary>What the patch adds to the code graph is saved under this. It changes nothing about the measurement.</summary>
    public required MemberAnalysisOrigin Origin { get; init; }

    /// <summary>The run of the same tests without the patch.</summary>
    public required int? BaselineTestRunId { get; init; }

    public int? ExperimentRunId { get; init; }

    /// <summary>The test that the patch should change, and what for. Null for a task that only adds tests.</summary>
    public TestChange? Change { get; init; }

    /// <summary>
    /// The changed and deleted files, as paths in the checkout. Empty for a model, whose answer only goes into the test file.
    /// </summary>
    public IReadOnlyList<string> ChangedFiles { get; init; } = [];
}

/// <summary>A test that the patch added, or one that it changed.</summary>
/// <param name="Assertions">Null when the analysis found none to count.</param>
public sealed record PatchTest(int MemberId, string Name, TestAssertions? Assertions);

/// <summary>What one function found out about a patch. Both lanes save this, and write it to the results.</summary>
public sealed record PatchMeasurement
{
    /// <summary>
    /// The tests that are new in the checkout, also when they don't compile or don't pass. For a task that has a test changed,
    /// the changed ones are among them.
    /// </summary>
    public IReadOnlyList<PatchTest> Tests { get; init; } = [];

    /// <summary>Null when TestMap or Docker failed before the build ended.</summary>
    public required bool? Compiled { get; init; }

    public bool TestsRan { get; init; }

    /// <summary>The rule is <c>passed</c>.</summary>
    public bool Passed { get; init; }

    public AttemptMetricComparison Metrics { get; init; } = AttemptMetricComparison.NotMeasured;

    /// <summary>What the change of a test had to keep and what it had to do. Empty for a task that only adds tests.</summary>
    public IReadOnlyList<AttemptCheck> Checks { get; init; } = [];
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
                Measured = impact.ImpactEvaluable,
                Checks = Checks
            };
        }
    }

    /// <summary>What counts as measured for a patch that never got to the build.</summary>
    public static PatchMeasurement Of(PatchProblem problem)
    {
        return new PatchMeasurement
        {
            Compiled = problem.Kind == TestFailureKind.Compilation ? false : null,
            FailureKind = problem.Kind,
            FailureStage = problem.Stage,
            FailureCategory = problem.Category,
            FailureSummary = problem.Summary,
            Errors = problem.Errors
        };
    }

    /// <summary>What whoever wrote the patch hears about it.</summary>
    public PatchFeedback ToFeedback(bool showScores)
    {
        return new PatchFeedback
        {
            Passed = Passed,
            Reason = RepairReasons.Of(Passed, Compiled == true, FailureKind, FailureStage),
            FailureKind = FailureKind,
            Errors = Errors,
            Summary = FailureSummary,
            StructuredErrors = StructuredErrors,
            Scores = showScores
                ? new PatchScores(
                    Metrics.CoverageBefore,
                    Metrics.CoverageAfter,
                    Metrics.MutationScoreBefore,
                    Metrics.MutationScoreAfter,
                    Checks.Count > 0
                        ? Checks.All(x => x.Held != false)
                        : Evidence.CoverageImproved || Evidence.MutationScoreImproved,
                    Checks.Count > 0 ? Checks.Where(x => x.Held == false).Select(x => x.ToString()).ToList() : null)
                : null
        };
    }

    /// <summary>The test of that name among the new ones, or any of them. Null when the code was never analyzed.</summary>
    public PatchTest? FindTest(string name)
    {
        return Tests.FirstOrDefault(x => x.Name == name) ?? Tests.FirstOrDefault();
    }

    /// <summary>How many milliseconds the test of that name ran, all its cases together. Null when it didn't.</summary>
    public double? TimeOf(string testName)
    {
        if (Run == null || string.IsNullOrWhiteSpace(testName)) return null;

        var matching = Run.Results.Where(x =>
        {
            var name = x.TestName;
            var arguments = name.IndexOf('(');
            if (arguments >= 0) name = name[..arguments];
            return name.Equals(testName, StringComparison.OrdinalIgnoreCase) ||
                   name.EndsWith("." + testName, StringComparison.OrdinalIgnoreCase) ||
                   name.EndsWith("+" + testName, StringComparison.OrdinalIgnoreCase);
        }).ToList();
        return matching.Count == 0 ? null : matching.Sum(x => x.Duration.TotalMilliseconds);
    }
}
