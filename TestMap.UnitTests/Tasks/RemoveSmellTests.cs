using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TestMap.Experiments.Execution;
using TestMap.Experiments.Measurement;
using TestMap.Experiments.Tasks;
using TestMap.Generation;
using TestMap.Generation.Agents;
using TestMap.Generation.Execution;
using TestMap.Models;
using TestMap.Models.AgentTools;
using TestMap.Models.Code;
using TestMap.Models.Configuration;
using TestMap.Models.Experiment;
using TestMap.Models.Results;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef.Entities.Coverage;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Entities.MutationTesting;
using TestMap.Persistence.Ef.Entities.Testing;
using TestMap.Persistence.Ef.Repositories.AgentTools;
using TestMap.Persistence.Ef.Repositories.Experiment;
using TestMap.Services.StaticAnalysis.Assertions;
using TestMap.Services.TestExecution;
using TestMap.Services.TestExecution.Images;
using TestMap.UnitTests.StaticAnalysis;
using TestMap.UnitTests.TestGeneration.Patches;

namespace TestMap.UnitTests.Tasks;

/// <summary>
/// Made-up patches for a test with a smell, from both lanes. The code is read by the compiler and XNoseNext as in a run. What the
/// tests covered and killed is made up, because only Docker could tell.
/// </summary>
[Trait("Category", "Unit")]
public sealed class RemoveSmellTests : IAsyncLifetime
{
    private const string Production = """
                                      namespace Shop;
                                      public class Price
                                      {
                                          public int Of(int count)
                                          {
                                              if (count < 0) return 0;
                                              return count * 2;
                                          }
                                      }
                                      """;

    private const string Smelly = """
                                      [Fact]
                                      public void Of_Counts()
                                      {
                                          var price = new Price();
                                          Assert.Equal(0, price.Of(-1));
                                          Assert.Equal(0, price.Of(0));
                                          Assert.Equal(2, price.Of(1));
                                      }
                                  """;

    private const string Tests = $$"""
                                   using Xunit;
                                   namespace Shop.Tests;
                                   public class PriceTests
                                   {
                                   {{Smelly}}

                                       [Fact]
                                       public void Of_Many()
                                       {
                                           Assert.Equal(200, new Price().Of(100));
                                       }
                                   }
                                   """;

    private const string Good = """
                                [Theory]
                                [InlineData(-1, 0)]
                                [InlineData(0, 0)]
                                [InlineData(1, 2)]
                                public void Of_Counts(int count, int expected)
                                {
                                    Assert.Equal(expected, new Price().Of(count));
                                }
                                """;

    private const string OneAssertionLess = """
                                            [Fact]
                                            public void Of_Counts()
                                            {
                                                var price = new Price();
                                                Assert.Equal(0, price.Of(0));
                                                Assert.Equal(2, price.Of(1));
                                            }
                                            """;

    private const string ALoop = """
                                 [Fact]
                                 public void Of_Counts()
                                 {
                                     foreach (var count in new[] { -1, 0, 1 })
                                         Assert.Equal(count < 0 ? 0 : count * 2, new Price().Of(count));
                                 }
                                 """;

    private const string NoAssertion = """
                                       [Fact]
                                       public void Of_Counts()
                                       {
                                           new Price().Of(1);
                                       }
                                       """;

    private const int Baseline = 1, KilledByTheFirstAssertion = 1, KilledByAny = 2, Survives = 3;

    private readonly RemoveSmellTask _task = new();
    private readonly ExperimentConfig _config = new() { Task = TaskNames.RemoveSmell, CandidateSmells = ["assertion-roulette"] };
    private AnalyzedRepository _repository = null!;
    private CandidateMethod _candidate = null!;
    private TestChange _change = null!;
    private int _runId, _candidateId;

    public async Task InitializeAsync()
    {
        _repository = await AnalyzedRepository.CreateAsync(Production, Tests);
        _candidate = Assert.Single(await _task.FindCandidatesAsync(new CandidateSearch(_config, _repository.Db, null!, KnownFlakyTests.None)));
        _change = (await _task.DescribeChangeAsync(_config, _repository.Db, KnownFlakyTests.None, _candidate))!;

        var db = _repository.Db;
        var run = new ExperimentRunEntity { Task = _task.Name };
        db.ExperimentRuns.Add(run);
        db.Mutants.AddRange(new[] { KilledByTheFirstAssertion, KilledByAny, Survives }.Select(id => new MutantEntity
        {
            Id = id, MemberId = _candidate.MemberId, MutatorName = $"Mutator {id}", ContentHash = $"{id}"
        }));
        await db.SaveChangesAsync();
        _runId = run.Id;
        _candidateId = await TestDatabase.AddCandidateAsync(db, run.Id, _candidate.MemberId, "Of");
        await AddRunAsync(Baseline, [], [KilledByTheFirstAssertion, KilledByAny]);
        db.ChangeTracker.Clear();
    }

    public async Task DisposeAsync()
    {
        await _repository.DisposeAsync();
    }

    [Fact]
    public void ATestWithTheSmell_IsFound_WithTheMethodItIsMeasuredWith()
    {
        Assert.Equal((SubjectKind.Test, "Of_Counts", "Of"), (_candidate.SubjectKind, _candidate.ExistingTestMethodName, _candidate.MethodName));
        Assert.Null(_candidate.LeftOutBecause);
        Assert.Equal(["assertion-roulette"], _change.Smells);
        Assert.Contains("more than two statements that start with `Assert`", _change.Asked.Problem);
        Assert.Contains("price.Of(-1)", _change.Asked.Code);
    }

    public static TheoryData<string, string, string, GeneratedTestClassification> Patches => new()
    {
        // lane, patch, the conditions that are broken, what it counts as
        { "model", "good", "", GeneratedTestClassification.ValidatedEvidencePositive },
        { "agent", "good", "", GeneratedTestClassification.ValidatedEvidencePositive },
        // A model can't take a test away, because its answer has to hold it.
        { "agent", "deletes the test", "tests-kept assertions-kept mutants-kept", GeneratedTestClassification.ValidatedLowImpact },
        { "model", "one assertion less", "mutants-kept", GeneratedTestClassification.ValidatedLowImpact },
        { "agent", "one assertion less", "mutants-kept", GeneratedTestClassification.ValidatedLowImpact },
        { "model", "a loop", "no-new-smell", GeneratedTestClassification.ValidatedLowImpact },
        { "agent", "a loop", "no-new-smell", GeneratedTestClassification.ValidatedLowImpact },
        { "model", "no assertion", "no-new-smell assertions-kept mutants-kept", GeneratedTestClassification.ValidatedLowImpact },
        { "agent", "nothing better", "smell-gone", GeneratedTestClassification.ValidatedLowImpact },
        { "agent", "production code too", "only-test-class", GeneratedTestClassification.ValidatedLowImpact },
        { "agent", "a line less", "lines-kept", GeneratedTestClassification.ValidatedLowImpact },
        { "model", "the smell in a new test", "smell-gone", GeneratedTestClassification.ValidatedLowImpact }
    };

    [Theory]
    [MemberData(nameof(Patches))]
    public async Task APatch_CountsByItsConditions(
        string lane, string patch, string broken, GeneratedTestClassification expected)
    {
        var moved = Smelly.Replace("Of_Counts", "Of_Counts_Again").Trim();
        var (test, helper, killed, notRun) = patch switch
        {
            "good" => (Good, "", Both, None),
            "deletes the test" => ("", "", new[] { KilledByAny }, None),
            "one assertion less" => (OneAssertionLess, "", new[] { KilledByAny }, None),
            "a loop" => (ALoop, "", Both, None),
            "no assertion" => (NoAssertion, "", None, None),
            "nothing better" => (Smelly.Trim().Replace("-1", "-2"), "", Both, None),
            "production code too" => (Good, "", Both, None),
            "a line less" => (Good, "", Both, new[] { 2 }),
            "the smell in a new test" => (Good, moved, Both, None),
            _ => throw new ArgumentOutOfRangeException(nameof(patch))
        };
        var build = new MadeUpRun(this, notRun, killed);

        var heard = lane == "model"
            ? await TryModelAsync(build, test, helper)
            : await TryAgentAsync(build, test, patch == "production code too" ? ["tests/PriceTests.cs", "src/Price.cs"] : ["tests/PriceTests.cs"]);

        Assert.True(heard.Passed);
        var saved = await _repository.Db.AttemptChecks.AsNoTracking().OrderBy(x => x.Id).ToListAsync();
        Assert.Equal(
            ["smell-gone", "no-new-smell", "tests-kept", "assertions-kept", "only-test-class", "lines-kept", "mutants-kept"],
            saved.Select(x => x.Name));
        Assert.Equal(broken, string.Join(' ', saved.Where(x => x.Held == false).Select(x => x.Name)));
        // Without the test, nobody can say whether its smell would be gone.
        Assert.Equal(patch == "deletes the test" ? 2 : 0, saved.Count(x => x.Held == null));
        Assert.All(saved.Where(x => x.Held == false), x => Assert.NotEmpty(x.Detail));
        var attempt = await _repository.Db.Attempts.AsNoTracking().SingleAsync(x => x.EndedAt != null && x.Id == saved[0].AttemptId);
        Assert.Equal(expected.ToString(), attempt.Outcome);
    }

    [Fact]
    public async Task TheNumbers_AreThoseBeforeAndAfter()
    {
        await TryModelAsync(new MadeUpRun(this, [], [KilledByAny]), OneAssertionLess, "");

        var saved = await _repository.Db.AttemptChecks.AsNoTracking().ToDictionaryAsync(x => x.Name, x => (x.BeforeValue, x.AfterValue));
        Assert.Equal((1, 0), saved["smell-gone"]);
        Assert.Equal((2, 2), saved["tests-kept"]);
        Assert.Equal((3, 2), saved["assertions-kept"]);
        Assert.Equal((4, 4), saved["lines-kept"]);
        Assert.Equal((2, 1), saved["mutants-kept"]);
        var detail = (await _repository.Db.AttemptChecks.AsNoTracking().SingleAsync(x => x.Name == "mutants-kept")).Detail;
        Assert.Contains("Mutator 1 in Of (mutant 1)", detail);
    }

    /// <summary>The test that was changed is the attempt's, so the results have its smells, metrics and assertions.</summary>
    [Fact]
    public async Task TheChangedTest_IsATestOfTheAttempt()
    {
        await TryAgentAsync(new MadeUpRun(this, [], Both), Good, ["tests/PriceTests.cs"]);

        var test = await _repository.Db.AttemptTests.AsNoTracking().SingleAsync();
        Assert.Equal("Of_Counts", test.TestName);
        var member = await _repository.Db.Members.AsNoTracking().SingleAsync(x => x.Id == test.MemberId);
        Assert.Contains("InlineData", member.FullString);
        Assert.NotNull(test.SourceTestMappingId);
    }

    /// <summary>Nothing ran, so nobody knows what was lost, but the code still says what it says.</summary>
    [Fact]
    public async Task APatchThatDoesNotBuild_IsNoSuccess_AndStillHasItsConditions()
    {
        var heard = await TryAgentAsync(new MadeUpRun(this, [], Both) { Builds = false }, Good, ["tests/PriceTests.cs"]);

        Assert.Equal((false, RepairReason.NotBuilt), (heard.Passed, heard.Reason));
        var saved = await _repository.Db.AttemptChecks.AsNoTracking().ToDictionaryAsync(x => x.Name, x => x.Held);
        Assert.Equal((true, null, null), (saved["smell-gone"], saved["lines-kept"], saved["mutants-kept"]));
        Assert.Equal(nameof(GeneratedTestClassification.ValidationFailed), (await AttemptAsync()).Outcome);
    }

    /// <summary>A repair is told which conditions don't hold, but only where it may see scores.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARepair_HearsWhatDoesNotHold(bool showScores)
    {
        var heard = await TryModelAsync(new MadeUpRun(this, [], [KilledByAny]), OneAssertionLess, "", showScores);

        Assert.Equal(RepairReason.PassedWithoutGain, heard.Reason);
        if (!showScores)
        {
            Assert.Null(heard.Scores);
            return;
        }

        Assert.False(heard.Scores!.Improved);
        Assert.StartsWith("mutants-kept: no (2 before, 1 after). Not killed any more: Mutator 1", Assert.Single(heard.Scores.Unmet!));
    }

    [Theory]
    [InlineData("Passed", false, true)]
    [InlineData("Failed", false, false)]
    [InlineData("", false, false)]
    [InlineData("Passed", true, false)]
    public void OnlyATestThatPassesAndIsNotFlaky_CanBeChosen(string outcome, bool flaky, bool eligible)
    {
        var reason = _task.IneligibilityReason(
            new CandidateFacts(_candidate, "run", outcome, new GapSelectionConfig(), ExistingTestIsFlaky: flaky));

        Assert.Equal(eligible, reason.Length == 0);
    }

    [Theory]
    [InlineData("", "needs the test smells")]
    [InlineData("eager", "'eager', which no test can have")]
    [InlineData("lack-of-cohesion", "belongs to a whole class")]
    public void AConfigWithoutSmellsThatATestCanHave_StopsTheRun(string smell, string message)
    {
        var config = new ExperimentConfig { Task = TaskNames.RemoveSmell, CandidateSmells = smell.Length == 0 ? [] : [smell] };

        var problem = Assert.Throws<InvalidOperationException>(() => TaskCatalog.BuiltIn.ForExperiment(config));

        Assert.Contains(message, problem.Message);
        Assert.Same(TaskCatalog.BuiltIn.Get("remove-smell"), TaskCatalog.BuiltIn.ForExperiment(_config));
    }

    [Fact]
    public void SmellsMeanNothing_ForAddingTests()
    {
        var problem = Assert.Throws<InvalidOperationException>(
            () => TaskCatalog.BuiltIn.ForExperiment(new ExperimentConfig { CandidateSmells = ["eager-test"] }));

        Assert.Contains("ExperimentConfig.CandidateSmells", problem.Message);
    }

    // ─── helpers ─────────────────────────────────────────────────────────────

    private static int[] Both => [KilledByTheFirstAssertion, KilledByAny];
    private static int[] None => [];

    private async Task<PatchFeedback> TryModelAsync(MadeUpRun build, string test, string helper, bool showScores = false)
    {
        var candidate = Candidate();
        await File.WriteAllTextAsync(_repository.TestFile, Tests);
        var answer = JsonSerializer.Serialize(new { testMethod = test, helperMethodsToAdd = helper.Length > 0 ? new[] { helper } : [] });
        var applied = await new ReplaceTestActionExecutor().ExecuteAsync(candidate, answer, "Of_Counts");
        Assert.Null(applied.ErrorMessage);
        _repository.SetFiles(await File.ReadAllTextAsync(_repository.TestFile));

        var attempts = new GenerationAttemptRepository(_repository.Db);
        var trial = new ModelTrial(
            Measurement(build), new AttemptMetricComparisonService(_repository.Db), attempts,
            new AssertionStrengthAnalyzer(AssertionPatternCatalog.ForProject(new ProjectModel())), new UnwatchedCheckout(), _task,
            candidate, _runId, Baseline, showScores, _change,
            attempt => new GenerationAttempt
            {
                CandidateMethodId = _candidateId, AttemptNumber = attempt.Number, StartedAt = DateTime.UtcNow
            });
        await trial.StartAsync(new PatchAttempt(1), default);
        var heard = await trial.TryAsync(new ModelPatch { Attempt = new(1), TestCode = answer, TestMethodName = "Of_Counts" }, default);
        await attempts.EndAsync(trial.Attempts[0]);
        return heard;
    }

    private async Task<PatchFeedback> TryAgentAsync(MadeUpRun build, string test, string[] changedFiles)
    {
        _repository.SetFiles(Tests.Replace(Smelly, test));
        var trial = new AgentTrial(
            Measurement(build), new ToolAttemptRepository(_repository.Db), new UnwatchedCheckout(), _task, Candidate(), _change,
            attempt => new ToolAttempt
            {
                ExperimentRunId = _runId, CandidateMethodId = _candidateId, AttemptNumber = attempt.Number,
                TargetedBaselineId = Baseline, ToolId = "codex"
            },
            _ => string.Empty,
            (_, _) => Task.CompletedTask);
        await trial.StartAsync(new PatchAttempt(1), default);
        return await trial.TryAsync(
            new AgentPatch { Attempt = new(1), Status = ToolRunStatus.Completed, ChangedFiles = changedFiles }, default);
    }

    private PatchMeasurementService Measurement(MadeUpRun build)
    {
        return new PatchMeasurementService(
            _repository.Context, build, _repository.AttemptAnalysis(), new AttemptMetricComparisonService(_repository.Db),
            new TestChangeChecks(_repository.Context, _repository.Db));
    }

    private CandidateMethodContext Candidate()
    {
        return new CandidateMethodContext
        {
            Method = _candidate, MethodSignature = _candidate.Signature, ContainingClass = "class Price",
            TestNamespace = "Shop.Tests", TestClassName = "PriceTests", TestFilePath = _repository.TestFile,
            SourceFilePath = _repository.SourceFile, SourceLocation = new CandidateSourceLocation(),
            SourceProjectPath = _repository.SourceProject, TestProjectPath = _repository.TestProject,
            TargetBuildFramework = "net10.0", SolutionFilePath = _repository.SolutionPath, ExampleTest = Smelly,
            TestClass = "PriceTests", TestFileContents = Tests, TestSupportContext = "", TestFramework = "xUnit",
            TestDependencies = "", CoverageGapSummary = ""
        };
    }

    private Task<AttemptEntity> AttemptAsync()
    {
        return _repository.Db.Attempts.AsNoTracking().SingleAsync(x => x.EndedAt != null);
    }

    /// <param name="notRun">The lines of the method that no test ran, counted from its first one.</param>
    /// <param name="killed">The mutants that the tests found.</param>
    private async Task AddRunAsync(int id, int[] notRun, int[] killed)
    {
        var db = _repository.Db;
        db.TestRuns.Add(new TestRunEntity { Id = id, RunId = $"run {id}", Success = true });
        db.TestResults.Add(new TestResultEntity { TestRunId = id, TestName = "Shop.Tests.PriceTests.Of_Many", Outcome = "Passed" });
        db.CoverageReports.Add(new CoverageReportEntity
        {
            Id = id, TestRunId = id, HasUsableCoverage = true, MeasurementPolicyVersion = "coverage-integrity-v1"
        });
        db.MemberCoverages.Add(new MemberCoverageEntity
        {
            Id = id, CoverageReportId = id, MemberId = _candidate.MemberId, AttributionStatus = "Mapped", Name = "Of",
            LinesValid = 4, LinesCovered = 4 - notRun.Length, LineRate = (4 - notRun.Length) / 4.0, FirstLine = 5
        });
        db.CoverageGaps.AddRange(notRun.Select(x => new CoverageGapEntity { MemberCoverageId = id, LineNumber = 5 + x, GapKind = "UncoveredLine" }));
        db.MutationTestingReports.Add(new MutationTestingReportEntity { Id = id, TestRunId = id });
        db.MutantResults.AddRange(new[] { KilledByTheFirstAssertion, KilledByAny, Survives }.Select(x => new MutantResultEntity
        {
            MutationTestingReportId = id, MutantId = x, Status = killed.Contains(x) ? "Killed" : "Survived"
        }));
        await db.SaveChangesAsync();
    }

    private sealed class MadeUpRun(RemoveSmellTests test, int[] notRun, int[] killed) : IBuildTestService
    {
        private const int Id = 2;
        public bool Builds { get; init; } = true;

        public async Task<TestRunModel> BuildTestAsync(BuildTestRunRequest request)
        {
            await test.AddRunAsync(Id, notRun, killed);
            return new TestRunModel
            {
                DbId = Id, Success = true,
                Results = [new TestResultModel { TestName = "Shop.Tests.PriceTests.Of_Many", Outcome = "Passed" }]
            };
        }

        public Task<DockerCompilationValidationResult> ValidateBuildAsync(
            string projectPath, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Builds
                ? DockerCompilationValidationResult.Success("")
                : DockerCompilationValidationResult.Failure("error CS1002"));
        }
    }
}
