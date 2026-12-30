using System.Reflection;
using TestMap.Models.AgentTools;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Mapping.Experiment;

namespace TestMap.UnitTests.Persistence;

[Trait("Category", "Unit")]
public sealed class AttemptMappingTests
{
    [Fact]
    public void ToEntity_AModelsAttemptThatRuns_HasNoEndAndNoOutcome()
    {
        var entity = new GenerationAttempt
        {
            CandidateMethodId = 1, ExperimentMatrixWorkItemId = 2, AttemptNumber = 3, ParentAttemptId = 4,
            StartedAt = DateTime.UtcNow
        }.ToEntity();

        Assert.Equal((AttemptKind.Model, 1, 2, 3, 4), (entity.Kind, entity.CandidateMethodId,
            entity.ExperimentMatrixWorkItemId!.Value, entity.AttemptNumber, entity.ParentAttemptId!.Value));
        Assert.Equal("Running", entity.Status);
        Assert.Null(entity.EndedAt);
        Assert.Null(entity.Outcome);
        Assert.Null(entity.FailureKind);
        Assert.Null(entity.TotalSeconds);
    }

    [Theory]
    [InlineData(true, true, true, TestFailureKind.None, "Completed", true, true)]
    [InlineData(true, true, false, TestFailureKind.Runtime, "RuntimeFailed", true, false)]
    [InlineData(true, false, false, TestFailureKind.Infrastructure, "InfrastructureFailed", true, null)]
    [InlineData(false, false, false, TestFailureKind.Compilation, "CompilationFailed", false, null)]
    // No test was built, so nothing is known about it.
    [InlineData(false, false, false, TestFailureKind.Generation, "GenerationFailed", null, null)]
    // What a failed test says about passing doesn't count when it never ran.
    [InlineData(false, false, true, TestFailureKind.Compilation, "CompilationFailed", false, null)]
    public void ToEntity_AModelsAttempt_SaysHowFarItsTestCame(bool compiled, bool ran, bool passed,
        TestFailureKind failure, string status, bool? savedCompiled, bool? savedPassed)
    {
        var entity = Ended(new Models.Experiment.TestExecution
        {
            CompilationSuccess = compiled, TestsExecuted = ran, TestPassed = passed, FailureKind = failure
        }).ToEntity();

        Assert.Equal(status, entity.Status);
        Assert.Equal(savedCompiled, entity.Compiled);
        Assert.Equal(savedPassed, entity.Passed);
        Assert.Equal(failure == TestFailureKind.None ? null : failure.ToString(), entity.FailureKind);
    }

    [Fact]
    public void ToEntity_AModelsAttempt_KeepsTheErrorsOfItsTest()
    {
        var attempt = Ended(new Models.Experiment.TestExecution
        {
            FailureKind = TestFailureKind.Compilation, FailureStage = "build", FailureCategory = "CompileError",
            FailureSummary = "CS0103", CompilationErrors = "T.cs(1,1): CS0103"
        });
        attempt.ErrorMessage = "failed";

        var entity = attempt.ToEntity();

        Assert.Equal(("build", "CompileError", "CS0103", "T.cs(1,1): CS0103"),
            (entity.FailureStage, entity.FailureCategory, entity.FailureSummary, entity.ErrorMessage));
    }

    /// <summary>The change isn't saved. That the two scores can't be compared has to be, because they don't show it.</summary>
    [Theory]
    [InlineData(1, 0.2, 0.5, 0.3, "Paired")]
    [InlineData(1, 0.2, 0.5, null, "ScopeMismatch")]
    [InlineData(1, null, 0.5, null, "MissingBaseline")]
    [InlineData(1, 0.2, null, null, "MissingPost")]
    [InlineData(1, null, null, null, "MissingBoth")]
    [InlineData(null, 0.2, null, null, "NotMeasured")]
    public void ToEntity_AModelsAttempt_SaysIfItsScoresCanBeCompared(int? testRun, double? before, double? after,
        double? change, string status)
    {
        var entity = Ended(new Models.Experiment.TestExecution
        {
            TestRunId = testRun, CoverageBefore = before, CoverageAfter = after, CoverageImprovement = change,
            BaselineMutationScore = before, MutationScoreAfter = after, MutationScoreImprovement = change
        }).ToEntity();

        Assert.Equal((before, after, status),
            (entity.CoverageBefore, entity.CoverageAfter, entity.CoverageMeasurementStatus));
        Assert.Equal((before, after, status),
            (entity.MutationScoreBefore, entity.MutationScoreAfter, entity.MutationMeasurementStatus));
        Assert.Equal(testRun == null ? null : EvaluationImpactPolicy.Version, entity.MeasurementPolicyVersion);
    }

    [Theory]
    [InlineData(ToolValidationOutcome.Passed, true, true)]
    [InlineData(ToolValidationOutcome.TestsFailed, true, false)]
    [InlineData(ToolValidationOutcome.BuildFailed, false, null)]
    [InlineData(ToolValidationOutcome.NotEvaluated, null, null)]
    [InlineData(ToolValidationOutcome.ConstraintViolation, null, null)]
    public void ToEntity_AnAgentsAttempt_SaysHowFarItsTestsCame(ToolValidationOutcome outcome, bool? compiled, bool? passed)
    {
        var entity = new ToolAttempt { ValidationOutcome = outcome }.ToEntity();

        Assert.Equal(AttemptKind.Agent, entity.Kind);
        Assert.Equal(compiled, entity.Compiled);
        Assert.Equal(passed, entity.Passed);
    }

    /// <summary>A column that means nothing for one kind is empty for it, and not 0.</summary>
    [Fact]
    public void ToEntity_NothingMeasured_LeavesNumbersAndTextsEmpty()
    {
        AttemptEntity[] entities =
        [
            Ended(null).ToEntity(), new GenerationAttempt { WorkspaceIntegrityStatus = "VerifiedClean" }.ToEntity(),
            new ToolAttempt { WorkspaceIntegrityStatus = "VerifiedClean" }.ToEntity()
        ];

        foreach (var entity in entities)
        foreach (var property in typeof(AttemptEntity).GetProperties(BindingFlags.Public | BindingFlags.Instance)
                     .Where(x => x.PropertyType == typeof(string) || Nullable.GetUnderlyingType(x.PropertyType) != null))
        {
            var value = property.GetValue(entity);
            Assert.False(value is "" or 0.0 && !property.Name.EndsWith("Seconds"), property.Name);
        }

        Assert.All(entities, x => Assert.Null(x.TestRunId));
        Assert.Null(entities[0].ExitCode);
        Assert.Null(entities[0].ChangedFilesCount);
        Assert.Null(entities[2].ChangedFilesCount);
    }

    private static GenerationAttempt Ended(Models.Experiment.TestExecution? execution)
    {
        return new GenerationAttempt
        {
            StartedAt = DateTime.UtcNow, CompletedAt = DateTime.UtcNow, WorkspaceIntegrityStatus = "VerifiedClean",
            TestExecution = execution
        };
    }
}
