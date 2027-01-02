using TestMap.App;
using TestMap.Experiments.Execution;
using TestMap.Experiments.Rules;
using TestMap.Experiments.Selection;
using TestMap.Models.Experiment;
using TestMap.Models.Results;
using TestMap.Models.Testing;
using TestMap.Rules;
using TestMap.Services.TestExecution;

namespace TestMap.Experiments.Measurement;

public interface IPatchMeasurementService
{
    Task<PatchMeasurement> MeasureAsync(PatchToMeasure patch, CancellationToken cancellationToken = default);
}

/// <summary>
/// Measures the code that is in the checkout: for models, for agents and for <c>generate-tests</c>. It builds the test project,
/// runs its tests with coverage and mutation testing, and compares them with the run before the patch.
/// </summary>
/// <remarks>
/// It doesn't know who wrote the patch, and nothing may be added here that depends on it. Putting the patch into the checkout, and
/// taking it out again, is up to the caller.
/// </remarks>
public sealed class PatchMeasurementService(
    ProjectContext context,
    IBuildTestService buildTest,
    PatchAnalysis analysis,
    IAttemptMetricComparisonService comparison,
    TestChangeChecks checks) : IPatchMeasurementService
{
    public async Task<PatchMeasurement> MeasureAsync(PatchToMeasure patch, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<PatchTest> tests = [];
        bool? compiled = null;
        try
        {
            // First, so that a patch that doesn't compile has its tests on record too.
            var code = await analysis.AnalyzeAsync(patch.Candidate.TestProjectPath, patch.Origin, cancellationToken);
            tests = patch.Change == null ? code.Added : [.. code.Changed.Select(x => x.Now), .. code.OnlyAdded];

            var build = await buildTest.ValidateBuildAsync(patch.Candidate.TestProjectPath, cancellationToken);
            compiled = build.IsSuccess;
            if (!build.IsSuccess)
                return new PatchMeasurement
                {
                    Tests = tests,
                    Checks = await checks.CheckAsync(patch, code, null, cancellationToken),
                    Compiled = false,
                    FailureKind = TestFailureKind.Compilation,
                    FailureStage = "build",
                    FailureCategory = "docker_compilation_validation_failed",
                    FailureSummary = "Docker build validation failed before test execution.",
                    Errors = build.LogText,
                    StructuredErrors = build.StructuredErrors
                };

            var run = await buildTest.BuildTestAsync(
                BuildTestRunRequest.CreateIteration(
                    patch.Candidate.TestProjectPath,
                    patch.Candidate.TargetBuildFramework,
                    patch.Candidate.ToTargetMemberDescriptor(),
                    string.IsNullOrWhiteSpace(patch.Candidate.SourceProjectPath) ? null : patch.Candidate.SourceProjectPath,
                    patch.ExperimentRunId,
                    isMutationBaseline: false,
                    patch.Origin));
            var metrics = await comparison.CompareAsync(
                patch.Candidate.Method.MemberId, patch.BaselineTestRunId, run.DbId > 0 ? run.DbId : null, cancellationToken);
            var before = await comparison.GetTestOutcomesAsync(patch.BaselineTestRunId, cancellationToken);
            return Judge(run, before, metrics) with
            {
                Tests = tests,
                Checks = await checks.CheckAsync(patch, code, run.DbId > 0 ? run.DbId : null, cancellationToken)
            };
        }
        catch (Exception problem) when (problem is not OperationCanceledException)
        {
            context.Project.Logger?.Error(problem, "A patch could not be measured.");
            return new PatchMeasurement
            {
                Tests = tests,
                Compiled = compiled,
                FailureKind = TestFailureKind.Infrastructure,
                FailureStage = "execution",
                FailureCategory = "unexpected_execution_exception",
                FailureSummary = $"The patch could not be measured: {problem.Message}",
                Errors = problem.ToString()
            };
        }
    }

    /// <summary>Whether a patch can be compared with this run.</summary>
    internal static bool IsUsableBaseline(TestRunModel run)
    {
        return run.Results.Count > 0 && run.FailureAnalysis == null;
    }

    /// <summary>What a run with the patch says. The project was built before it.</summary>
    /// <param name="before">How the tests ended without the patch. Null when that isn't known.</param>
    internal static PatchMeasurement Judge(
        TestRunModel run, IReadOnlyCollection<TestOutcome>? before, AttemptMetricComparison metrics)
    {
        var passing = OutcomeRules.Passed(run, before);
        var measured = new PatchMeasurement
        {
            Compiled = run.FailureAnalysis?.Stage is not ("restore" or "build"),
            TestsRan = run.Results.Count > 0,
            Passed = passing.Passed,
            Metrics = metrics,
            Run = run
        };
        if (passing.Passed) return measured;

        // Without a failed test, a part of the tests didn't run, and the ones that did can't make up for it.
        if (run.FailureAnalysis is { } failure && passing.Failed.Count == 0)
            return measured with
            {
                FailureKind = FailureKindOf(failure),
                FailureStage = failure.Stage,
                FailureCategory = failure.Category,
                FailureSummary = failure.Summary,
                Errors = failure.Evidence
            };

        if (passing.Failed.Count == 0 && passing.NewlySkipped.Count > 0)
        {
            var names = string.Join(", ", passing.NewlySkipped.Select(x => x.TestName).Distinct());
            var skipped = $"Skipped, and not skipped before the attempt: {names}. Every test has to run.";
            return measured with
            {
                FailureKind = TestFailureKind.Runtime,
                FailureStage = "test",
                FailureCategory = "test_skipped",
                FailureSummary = skipped,
                Errors = skipped
            };
        }

        return measured with
        {
            FailureKind = TestFailureKind.Runtime,
            FailureStage = "test",
            FailureCategory = "test_failed",
            FailureSummary = $"{passing.Failed.Count} generated test assertion or execution failure(s).",
            Errors = passing.Failed.Count == 0
                ? "No test ran."
                : string.Join(Environment.NewLine, passing.Failed.Select(Describe).Distinct())
        };
    }

    private static string Describe(TestResultModel test)
    {
        return string.IsNullOrWhiteSpace(test.ErrorMessage)
            ? $"{test.TestName} ended with the outcome {test.Outcome}, without a message."
            : test.ErrorMessage;
    }

    [Rule(RuleGroup.Outcome, 2, "failure-kind", "What kind of failure did an attempt end in?",
        Steps =
        [
            "`Generation`: the reply of a model held no test, or the test couldn't be put into the test file.",
            "`Compilation`: the [check before the build](#build-check) or the build itself found errors, or the " +
            "stage of the [failed run](#failed-run) is `restore` or `build`.",
            "`Runtime`: a test didn't pass, no test ran, or the stage is `test` or `coverage`.",
            "`Infrastructure`: the stage is `infrastructure`, the baseline run before the attempt failed, or " +
            "TestMap itself had an error.",
            "`Unknown`: the stage is `unknown`."
        ],
        Notes =
        [
            "One function measures the patch of a model and of an agent, so both get the same kinds.",
            "A failed assertion is `Runtime` too. TestMap doesn't tell the two apart.",
            "An agent that ran out of time, broke or changed nothing isn't measured. It has no failure kind in `attempts`, and " +
            "`status` says how it ended."
        ],
        Recorded = "`attempts`: `failure_kind`, `failure_stage` and `failure_category`")]
    private static TestFailureKind FailureKindOf(FailureAnalysisModel failure)
    {
        return failure.Stage switch
        {
            "restore" or "build" => TestFailureKind.Compilation,
            "test" or "coverage" => TestFailureKind.Runtime,
            "infrastructure" => TestFailureKind.Infrastructure,
            _ => TestFailureKind.Unknown
        };
    }
}
