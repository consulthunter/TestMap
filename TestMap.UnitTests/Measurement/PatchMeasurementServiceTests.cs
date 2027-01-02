using TestMap.App;
using TestMap.Experiments.Execution;
using TestMap.Experiments.Measurement;
using TestMap.Experiments.Rules;
using TestMap.Experiments.Tasks;
using TestMap.Models;
using TestMap.Models.AgentTools;
using TestMap.Models.Code;
using TestMap.Models.Experiment;
using TestMap.Models.Results;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef.Mapping.Experiment;
using TestMap.Rules;
using TestMap.Services.TestExecution;

namespace TestMap.UnitTests.Measurement;

public sealed class PatchMeasurementServiceTests
{
    private static readonly AddTestsTask AddTests = new();

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(0.0, 1.01, GeneratedTestClassification.ValidatedEvidencePositive)]
    [InlineData(0.0101, 0.0, GeneratedTestClassification.ValidatedEvidencePositive)]
    [InlineData(0.0, 0.0, GeneratedTestClassification.ValidatedLowImpact)]
    [InlineData(null, null, GeneratedTestClassification.ValidatedImpactUnknown)]
    public void WhenEveryTestPasses_TheGainDecides(double? coverage, double? mutation, GeneratedTestClassification expected)
    {
        var measured = PatchMeasurementService.Judge(Run(("New", "Passed", null)), null, Metrics(coverage, mutation));

        Assert.True(measured.Passed);
        Assert.Equal(TestFailureKind.None, measured.FailureKind);
        Assert.Equal(expected, AddTests.Judge(measured.Evidence).Outcome);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ATestThatWasSkippedBefore_ChangesNothing()
    {
        var measured = PatchMeasurementService.Judge(
            Run(("New", "Passed", null), ("Old", "NotExecuted", "Not today")), [new("Old", "NotExecuted")], Metrics(0.1, 0));

        Assert.True(measured.Passed);
        Assert.Null(measured.Errors);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void OnlyMessagesOfFailedTests_ReachTheNextPrompt()
    {
        var measured = PatchMeasurementService.Judge(
            Run(("New", "Failed", "Expected 3"), ("Old", "NotExecuted", "Not today"), ("Other", "Failed", null)),
            [new("Old", "NotExecuted")], Metrics(0, 0));

        Assert.False(measured.Passed);
        Assert.Equal("test_failed", measured.FailureCategory);
        Assert.Contains("Expected 3", measured.Errors);
        Assert.Contains("Other ended with the outcome Failed", measured.Errors);
        Assert.DoesNotContain("Not today", measured.Errors);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ANewTestThatIsSkipped_IsNoPass()
    {
        var measured = PatchMeasurementService.Judge(
            Run(("New", "NotExecuted", "Later"), ("Old", "Passed", null)), [new("Old", "Passed")], Metrics(0.1, 0));

        Assert.False(measured.Passed);
        Assert.Equal("test_skipped", measured.FailureCategory);
        Assert.Contains("New", measured.Errors);
        Assert.Equal(GeneratedTestClassification.FailedEvidencePositive, AddTests.Judge(measured.Evidence).Outcome);
    }

    /// <summary>It was built before, so a run without a result doesn't say that the code is wrong.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(null, true, TestFailureKind.Runtime)]
    [InlineData("build", false, TestFailureKind.Compilation)]
    [InlineData("coverage", true, TestFailureKind.Runtime)]
    [InlineData("infrastructure", true, TestFailureKind.Infrastructure)]
    public void ARunWithoutAResult_IsToldFromABuildThatFailed(string? stage, bool compiled, TestFailureKind kind)
    {
        var run = Run();
        if (stage != null) run.FailureAnalysis = new FailureAnalysisModel { Stage = stage, Category = "c", Summary = "s" };

        var measured = PatchMeasurementService.Judge(run, null, Metrics(null, null));

        Assert.Equal((compiled, kind, false), (measured.Compiled, measured.FailureKind, measured.TestsRan));
        Assert.Equal(GeneratedTestClassification.ValidationFailed, AddTests.Judge(measured.Evidence).Outcome);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Measure_WhenItDoesNotCompile_RunsNoTest_AndSaysWhatTheCompilerSaid()
    {
        var buildTest = new FakeBuildTest { Build = DockerCompilationValidationResult.Failure("CS1002: ; expected", "[{}]") };

        var measured = await Service(buildTest).MeasureAsync(Patch(MemberAnalysisOrigin.ToolAttempt(1)));

        Assert.Empty(buildTest.Runs);
        Assert.False(measured.Compiled);
        Assert.Equal((TestFailureKind.Compilation, "build"), (measured.FailureKind, measured.FailureStage));
        Assert.Equal(("CS1002: ; expected", "[{}]"), (measured.Errors, measured.StructuredErrors));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Measure_WhenTestMapOrDockerFails_BlamesNobody()
    {
        var buildTest = new FakeBuildTest { Problem = new InvalidOperationException("Docker is gone") };

        var measured = await Service(buildTest).MeasureAsync(Patch(MemberAnalysisOrigin.ToolAttempt(1)));

        Assert.Equal((true, TestFailureKind.Infrastructure), (measured.Compiled, measured.FailureKind));
        Assert.Contains("Docker is gone", measured.FailureSummary);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void TheTimeOfATest_IsThatOfAllItsCases()
    {
        var run = new TestRunModel
        {
            Results =
            [
                new TestResultModel { TestName = "DemoTests.New(x: 1)", Duration = TimeSpan.FromMilliseconds(3.5) },
                new TestResultModel { TestName = "DemoTests.New(x: 2)", Duration = TimeSpan.FromMilliseconds(4.25) },
                new TestResultModel { TestName = "DemoTests.Renew", Duration = TimeSpan.FromMilliseconds(100) }
            ]
        };
        var measured = new PatchMeasurement { Compiled = true, Run = run };

        Assert.Equal(7.75, measured.TimeOf("New"));
        Assert.Null(measured.TimeOf("Other"));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ARunThatDidNotFindTheMethodInItsCoverage_IsStillABaseline()
    {
        var run = new GeneratedTestRunModel
        {
            MethodCoverage = null, MethodCoverageStatus = "TargetTypeNotFound",
            Results = [new TestResultModel { TestName = "DemoTests.Existing", Outcome = "Passed" }]
        };

        Assert.True(PatchMeasurementService.IsUsableBaseline(run));
    }

    /// <summary>The reason for having one function. Only where the rows are saved may differ.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("Passed")]
    [InlineData("Failed")]
    public async Task AModelAndAnAgentWithTheSamePatch_GetTheSameColumns(string outcome)
    {
        var buildTest = new FakeBuildTest { Result = Run(("New", outcome, "why")) };
        var byModel = await Service(buildTest).MeasureAsync(Patch(MemberAnalysisOrigin.LlmAttempt(5)));
        var byAgent = await Service(buildTest).MeasureAsync(Patch(MemberAnalysisOrigin.ToolAttempt(5)));
        Assert.Equal(byModel, byAgent with { Tests = byModel.Tests });
        Assert.Equal([MemberOrigin.LlmAttempt, MemberOrigin.ToolAttempt], buildTest.Runs.Select(x => x.Attempt!.Kind));
        Assert.Equivalent(buildTest.Runs[0].TargetMember, buildTest.Runs[1].TargetMember);

        var agent = new ToolAttempt { RunStatus = ToolRunStatus.Completed, CompletedAt = DateTime.UtcNow };
        agent.Take(byAgent, AddTests.Judge(byAgent.Evidence).Outcome);
        var saved = agent.ToEntity();
        var expected = new GenerationAttempt
        {
            CompletedAt = DateTime.UtcNow,
            TestExecution = ModelTrial.ToTestExecution(
                byModel, AddTests.Judge(byModel.Evidence).Outcome)
        }.ToEntity();

        Assert.Equal(
            (expected.Outcome, expected.Compiled, expected.Passed, expected.FailureKind, expected.FailureStage,
                expected.FailureCategory, expected.FailureSummary, expected.ErrorMessage),
            (saved.Outcome, saved.Compiled, saved.Passed, saved.FailureKind, saved.FailureStage,
                saved.FailureCategory, saved.FailureSummary, saved.ErrorMessage));
        Assert.Equal(
            (expected.CoverageBefore, expected.CoverageAfter, expected.CoverageMeasurementStatus, expected.MutationScoreBefore,
                expected.MutationScoreAfter, expected.MutationMeasurementStatus, expected.TestRunId, expected.MeasurementPolicyVersion),
            (saved.CoverageBefore, saved.CoverageAfter, saved.CoverageMeasurementStatus, saved.MutationScoreBefore,
                saved.MutationScoreAfter, saved.MutationMeasurementStatus, saved.TestRunId, saved.MeasurementPolicyVersion));
    }

    /// <summary>An agent's code that doesn't compile used to count as compiled in the results, because its run was saved.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void AnAgentsCodeThatDoesNotCompile_IsNotCompiled()
    {
        var attempt = new ToolAttempt { RunStatus = ToolRunStatus.Completed };
        attempt.Take(
            new PatchMeasurement { Compiled = false, FailureKind = TestFailureKind.Compilation, FailureStage = "build" },
            GeneratedTestClassification.ValidationFailed);

        var saved = attempt.ToEntity();

        Assert.Equal(ToolValidationOutcome.BuildFailed, attempt.ValidationOutcome);
        Assert.False(saved.Compiled);
        Assert.Null(saved.Passed);
        Assert.Equal(("Compilation", "build"), (saved.FailureKind, saved.FailureStage));
    }

    private static PatchMeasurementService Service(FakeBuildTest buildTest)
    {
        var context = new ProjectContext(new ProjectModel());
        // The project isn't among the analyzed ones, so the analysis does nothing.
        var analysis = new PatchAnalysis(context, null!, null!, null!, null!, null!);
        return new PatchMeasurementService(context, buildTest, analysis, new FixedComparison(), new TestChangeChecks(context, null!));
    }

    private static PatchToMeasure Patch(MemberAnalysisOrigin origin)
    {
        return new PatchToMeasure
        {
            Candidate = PatchAnalysisTests.MakeContext("/repo/Tests/T.csproj"), Origin = origin,
            BaselineTestRunId = 3, ExperimentRunId = 4
        };
    }

    private static TestRunModel Run(params (string Name, string Outcome, string? Message)[] results)
    {
        return new TestRunModel
        {
            DbId = 7,
            Results = results.Select(x => new TestResultModel
                { TestName = x.Name, Outcome = x.Outcome, ErrorMessage = x.Message }).ToList()
        };
    }

    private static AttemptMetricComparison Metrics(double? coverage, double? mutation)
    {
        return new AttemptMetricComparison(
            coverage.HasValue ? 0.5 : null, 0.5 + coverage, coverage, coverage.HasValue ? "Paired" : "MissingBoth",
            mutation.HasValue ? 50 : null, 50 + mutation, mutation, mutation.HasValue ? "Paired" : "MissingBoth",
            coverage.HasValue && mutation.HasValue ? "Complete" : "Missing");
    }

    private sealed class FakeBuildTest : IBuildTestService
    {
        public DockerCompilationValidationResult Build { get; init; } = DockerCompilationValidationResult.Success("");
        public TestRunModel Result { get; init; } = Run();
        public Exception? Problem { get; init; }
        public List<BuildTestRunRequest> Runs { get; } = [];

        public Task<TestRunModel> BuildTestAsync(BuildTestRunRequest request)
        {
            Runs.Add(request);
            return Problem == null ? Task.FromResult(Result) : throw Problem;
        }

        public Task<DockerCompilationValidationResult> ValidateBuildAsync(
            string projectPath, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Build);
        }
    }

    private sealed class FixedComparison : IAttemptMetricComparisonService
    {
        public Task<AttemptMetricComparison> CompareAsync(
            int targetMemberId, int? baselineTestRunId, int? postTestRunId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Metrics(0.1, 2));
        }

        public Task<IReadOnlyList<TestOutcome>?> GetTestOutcomesAsync(
            int? testRunId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<TestOutcome>?>([]);
        }
    }
}
