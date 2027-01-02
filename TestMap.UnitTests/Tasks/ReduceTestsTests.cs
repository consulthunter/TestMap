using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using TestMap.Experiments.Execution;
using TestMap.Experiments.Measurement;
using TestMap.Experiments.Rules;
using TestMap.Experiments.Tasks;
using TestMap.Generation;
using TestMap.Generation.Agents;
using TestMap.Generation.Execution;
using TestMap.Models;
using TestMap.Models.AgentTools;
using TestMap.Models.Code;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Testing.Generation;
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
/// Made-up patches for a group of tests, from both lanes and from the deletion without a model. The code is read by the compiler
/// as in a run. What the tests covered and killed is made up, because only Docker could tell.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ReduceTestsTests : IAsyncLifetime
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

    private const string Tests = """
                                 using Xunit;
                                 namespace Shop.Tests;
                                 public class PriceTests
                                 {
                                     [Fact]
                                     public void Of_Negative() { Assert.Equal(0, new Price().Of(-1)); }

                                     [Fact]
                                     public void Of_Hundred() { Assert.Equal(200, new Price().Of(100)); }

                                     [Fact]
                                     public void Of_One() { Assert.Equal(2, new Price().Of(1)); }

                                     [Fact]
                                     public void Of_One_Again() { Assert.Equal(2, new Price().Of(1)); }
                                 }
                                 """;

    private const string OneTheory = """
                                     [Theory]
                                     [InlineData(1, 2)]
                                     [InlineData(50, 100)]
                                     [InlineData(100, 200)]
                                     public void Of_Counts(int count, int expected)
                                     {
                                         Assert.Equal(expected, new Price().Of(count));
                                     }
                                     """;

    private const string Hundred = "[Fact]\npublic void Of_Hundred() { Assert.Equal(200, new Price().Of(100)); }";
    private const string One = "[Fact]\npublic void Of_One() { Assert.Equal(2, new Price().Of(1)); }";
    private const string Again = "[Fact]\npublic void Of_One_Again() { Assert.Equal(2, new Price().Of(1)); }";
    private const int Baseline = 1, KilledByNegative = 1, KilledByTheGroup = 2, Survives = 3;

    private readonly ReduceTestsTask _task = new();
    private readonly ExperimentConfig _config = new() { Task = TaskNames.ReduceTests };
    private AnalyzedRepository _repository = null!;
    private CandidateMethod _candidate = null!;
    private TestChange _change = null!;
    private int _runId, _candidateId;

    public async Task InitializeAsync()
    {
        _repository = await AnalyzedRepository.CreateAsync(Production, Tests);
        var db = _repository.Db;
        var method = await db.Members.AsNoTracking().SingleAsync(x => x.Name == "Of");
        db.Mutants.AddRange(new[] { KilledByNegative, KilledByTheGroup, Survives }.Select(id => new MutantEntity
        {
            Id = id, MemberId = method.Id, MutatorName = $"Mutator {id}", ContentHash = $"{id}"
        }));
        await db.SaveChangesAsync();
        await AddRunAsync(
            Baseline, method.Id, [], [KilledByNegative, KilledByTheGroup],
            [("Of_Negative", 1), ("Of_Hundred", 1), ("Of_One", 1), ("Of_One_Again", 1)]);
        await AddKillersAsync();

        _candidate = Assert.Single(await FindAsync(KnownFlakyTests.None));
        _change = (await _task.DescribeChangeAsync(_config, db, KnownFlakyTests.None, _candidate))!;
        var run = new ExperimentRunEntity { Task = _task.Name };
        db.ExperimentRuns.Add(run);
        await db.SaveChangesAsync();
        _runId = run.Id;
        _candidateId = await TestDatabase.AddCandidateAsync(db, run.Id, _candidate.MemberId, "Of");
        db.ChangeTracker.Clear();
    }

    public async Task DisposeAsync()
    {
        await _repository.DisposeAsync();
    }

    [Fact]
    public async Task ARedundantTestAndTheOneThatTakesItsPlace_AreAGroup()
    {
        Assert.Equal(
            (SubjectKind.TestGroup, "Shop.Tests.PriceTests: Of_Hundred, Of_One, Of_One_Again", "Of_Hundred", "Of"),
            (_candidate.SubjectKind, _candidate.SubjectName, _candidate.ExistingTestMethodName, _candidate.MethodName));
        Assert.Null(_candidate.LeftOutBecause);
        Assert.Null(_candidate.SubjectMemberId);
        Assert.Equal(3, _candidate.SubjectTestMemberIds.Count);
        Assert.Equal(_candidate.SubjectTestMemberIds, _change.Group);
        Assert.Equal(
            "- Of_Hundred is needed.\n" +
            "- Of_One adds nothing: every mutant that it kills or runs is also killed or run by Of_Hundred.\n" +
            "- Of_One_Again adds nothing: every mutant that it kills or runs is also killed or run by Of_Hundred.",
            _change.Asked.Problem);
        Assert.DoesNotContain("Of_Negative", _change.Asked.Code);

        // Without the flaky one, the others are still a group.
        var flaky = new KnownFlakyTests(["a.dll Shop.Tests.PriceTests Shop.Tests.PriceTests.Of_Hundred"], true);
        Assert.Equal("Shop.Tests.PriceTests: Of_One, Of_One_Again", Assert.Single(await FindAsync(flaky)).SubjectName);
    }

    [Fact]
    public async Task AGroupThatIsNotRedundantAnyMore_StopsItsAttempts()
    {
        _candidate.SubjectTestMemberIds = _candidate.SubjectTestMemberIds.Take(1).ToList();

        var problem = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _task.DescribeChangeAsync(_config, _repository.Db, KnownFlakyTests.None, _candidate));

        Assert.Contains("is redundant any more", problem.Message);
    }

    public static TheoryData<string, string, string, GeneratedTestClassification, string> Patches => new()
    {
        // lane, patch, the conditions that are broken, what it counts as, tests and cases before and after
        { "model", "one theory", "", GeneratedTestClassification.ValidatedEvidencePositive, "3->1 3->3" },
        { "agent", "one theory", "", GeneratedTestClassification.ValidatedEvidencePositive, "3->1 3->3" },
        { "deletion", "", "", GeneratedTestClassification.ValidatedEvidencePositive, "3->1 3->1" },
        { "model", "a needed one goes", "mutants-kept", GeneratedTestClassification.ValidatedLowImpact, "3->0 3->0" },
        { "agent", "a needed one goes", "mutants-kept", GeneratedTestClassification.ValidatedLowImpact, "3->0 3->0" },
        { "model", "nothing", "group-smaller", GeneratedTestClassification.ValidatedLowImpact, "3->3 3->3" },
        { "agent", "nothing", "group-smaller", GeneratedTestClassification.ValidatedLowImpact, "3->3 3->3" },
        { "agent", "another test goes too", "other-tests-kept mutants-kept", GeneratedTestClassification.ValidatedLowImpact, "3->1 3->3" },
        { "agent", "another test changes", "other-tests-kept", GeneratedTestClassification.ValidatedLowImpact, "3->1 3->3" },
        { "agent", "production code too", "only-test-class", GeneratedTestClassification.ValidatedLowImpact, "3->1 3->3" },
        { "model", "a line less", "lines-kept", GeneratedTestClassification.ValidatedLowImpact, "3->1 3->3" }
    };

    [Theory]
    [MemberData(nameof(Patches))]
    public async Task APatch_CountsByItsConditions(
        string lane, string patch, string broken, GeneratedTestClassification expected, string numbers)
    {
        var build = new MadeUpRun(
            this, patch == "a line less" ? [2] : [],
            patch switch
            {
                "a needed one goes" => [KilledByNegative],
                "another test goes too" => [KilledByTheGroup],
                _ => [KilledByNegative, KilledByTheGroup]
            },
            lane == "deletion" ? [("Of_Hundred", 1)]
            : patch == "nothing" ? [("Of_Hundred", 1), ("Of_One", 1), ("Of_One_Again", 1)]
            : patch == "a needed one goes" ? [("Of_Negative", 1)]
            : [("Of_Counts", 3)]);
        string[] tests = patch switch { "nothing" => [Hundred, One, Again], "a needed one goes" => [], _ => [OneTheory] };

        var heard = lane switch
        {
            "deletion" => await TryDeletionAsync(build),
            "model" => await TryModelAsync(build, tests),
            _ => await TryAgentAsync(build, tests, patch)
        };

        Assert.True(heard.Passed);
        var saved = await _repository.Db.AttemptChecks.AsNoTracking().OrderBy(x => x.Id).ToDictionaryAsync(x => x.Name);
        Assert.Equal(
            [
                "group-smaller", "lines-kept", "mutants-kept", "only-test-class", "other-tests-kept", "running-time-ms", "test-cases",
                "test-file-lines"
            ],
            saved.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(broken, string.Join(' ', saved.Values.Where(x => x.Held == false).OrderBy(x => x.Id).Select(x => x.Name)));
        Assert.All(saved.Values.Where(x => x.Held == false), x => Assert.NotEmpty(x.Detail));
        Assert.Equal(
            numbers, string.Join(' ', new[] { "group-smaller", "test-cases" }.Select(x => $"{saved[x].BeforeValue}->{saved[x].AfterValue}")));
        var (lines, time) = (saved["test-file-lines"], saved["running-time-ms"]);
        Assert.Equal(13, lines.BeforeValue);
        if (lane == "deletion") Assert.Equal(9, lines.AfterValue);
        Assert.Equal(30, time.BeforeValue);
        var attempt = await _repository.Db.Attempts.AsNoTracking().SingleAsync(x => x.EndedAt != null && x.Id == lines.AttemptId);
        Assert.Equal(expected.ToString(), attempt.Outcome);
    }

    [Fact]
    public async Task TheDeletion_AsksNoModel()
    {
        await TryDeletionAsync(new MadeUpRun(this, [], [KilledByNegative, KilledByTheGroup], [("Of_Hundred", 1)]));

        var attempt = await _repository.Db.Attempts.AsNoTracking().SingleAsync(x => x.EndedAt != null);
        Assert.Equal((TokenUsageVocabulary.NotApplicable, (int?)null), (attempt.UsageStatus, attempt.InputTokens));
        Assert.Empty(await _repository.Db.AttemptTests.AsNoTracking().ToListAsync());
    }

    /// <summary>A group that doesn't pass isn't a success, and its numbers don't count as conditions that nobody knows.</summary>
    [Fact]
    public void TheNumbers_DecideNothing()
    {
        var attempt = new AttemptEvidence
        {
            Compiled = true, TestsRan = true, AllTestsPassed = true,
            Checks =
            [
                new AttemptCheck("group-smaller", true, 3, 1), new AttemptCheck("test-cases", null, 3, 3),
                new AttemptCheck("mutants-kept", true, 2, 2)
            ]
        };

        Assert.Equal(GeneratedTestClassification.ValidatedEvidencePositive, _task.Judge(attempt).Outcome);
        Assert.Equal(GeneratedTestClassification.FailedEvidencePositive, _task.Judge(attempt with { AllTestsPassed = false }).Outcome);
        Assert.Equal("group-smaller=yes;test-cases=3->3;mutants-kept=yes", AttemptCheck.Summarize(attempt.Checks));
        Assert.Equal(
            GeneratedTestClassification.ValidatedImpactUnknown,
            _task.Judge(attempt with { Checks = [.. attempt.Checks, new AttemptCheck("lines-kept", null, Detail: "No coverage.")] }).Outcome);
    }

    [Fact]
    public void TestsThatShareOne_AreOneGroup()
    {
        var groups = TestGroupRules.Group(
        [
            new RedundantTest(1, [10]), new RedundantTest(2, [20, 21]), new RedundantTest(3, []), new RedundantTest(4, [10, 20])
        ]);

        Assert.Equal(["1,2,4,10,20,21", "3"], groups.Select(x => string.Join(',', x)).Order());
    }

    [Theory]
    [InlineData(TestGenerationApproach.Deletion, TaskNames.ReduceTests, true)]
    [InlineData(TestGenerationApproach.Naive, TaskNames.ReduceTests, true)]
    [InlineData(TestGenerationApproach.MetricsDriven, TaskNames.ReduceTests, false)]
    [InlineData(TestGenerationApproach.Deletion, TaskNames.AddTests, false)]
    public void TheDeletion_IsOnlyForGroups(TestGenerationApproach approach, string task, bool allowed)
    {
        var problem = Record.Exception(() => ExperimentConfigurationValidator.ValidateMatrixSettings(
            new ExperimentConfig { Task = task, Approaches = [approach] }));

        Assert.Equal(allowed, problem == null);
    }

    [Fact]
    public void AnAgent_IsToldWhichTestsCanGo()
    {
        var card = AgentTaskCard.Create(
            new PatchTask(_task.Name, Candidate(), _candidate, _task.MayChange, _change.Asked), _repository.Context.Project.DirectoryPath!,
            "/workspace/repo");

        Assert.Contains("Target tests: Shop.Tests.PriceTests: Of_Hundred, Of_One, Of_One_Again", card.Prompt);
        Assert.Contains("What mutation testing found out about the target tests:\n- Of_Hundred is needed.", card.Prompt.ReplaceLineEndings("\n"));
        Assert.Contains("The target tests:", card.Prompt);
        Assert.Equal("agent-tool-group-card-v1", AgentTaskCard.VersionFor(_task.MayChange));
    }

    // ─── helpers ─────────────────────────────────────────────────────────────

    private Task<IReadOnlyList<CandidateMethod>> FindAsync(KnownFlakyTests flaky)
    {
        return _task.FindCandidatesAsync(new CandidateSearch(_config, _repository.Db, null!, flaky));
    }

    private async Task<PatchFeedback> TryModelAsync(MadeUpRun build, string[] tests)
    {
        await File.WriteAllTextAsync(_repository.TestFile, Tests);
        var answer = JsonSerializer.Serialize(new { tests });
        var applied = await new ReplaceTestGroupActionExecutor().ExecuteAsync(Candidate(), answer, "Of_Counts", _change.Asked);
        Assert.Null(applied.ErrorMessage);
        // The file with the same tests is the same file, to the letter.
        if (tests.Length == 3) Assert.Equal(Tests, await File.ReadAllTextAsync(_repository.TestFile));

        var (trial, attempts) = Trial(build);
        await trial.StartAsync(new PatchAttempt(1), default);
        _repository.SetFiles(await File.ReadAllTextAsync(_repository.TestFile));
        var heard = await trial.TryAsync(new ModelPatch { Attempt = new(1), TestCode = answer, TestMethodName = "Of_Counts" }, default);
        await attempts.EndAsync(trial.Attempts[0]);
        return heard;
    }

    private async Task<PatchFeedback> TryDeletionAsync(MadeUpRun build)
    {
        await File.WriteAllTextAsync(_repository.TestFile, Tests);
        var (trial, attempts) = Trial(build);
        var watched = new ReadsTheFile(trial, _repository);
        await new DeletionPatchWriter().WriteAsync(
            new PatchTask(_task.Name, Candidate(), _candidate, _task.MayChange, _change.Asked), watched);
        await attempts.EndAsync(Assert.Single(trial.Attempts));
        return watched.Heard!;
    }

    private async Task<PatchFeedback> TryAgentAsync(MadeUpRun build, string[] tests, string patch)
    {
        var old = Tests[Tests.IndexOf("    [Fact]\n    public void Of_Hundred", StringComparison.Ordinal)..];
        var code = Tests.Replace(old, string.Join("\n\n", tests) + "\n}");
        if (patch == "another test goes too")
            code = code.Replace("    [Fact]\n    public void Of_Negative() { Assert.Equal(0, new Price().Of(-1)); }\n", "");
        if (patch == "another test changes") code = code.Replace("Of(-1)", "Of(-2)");
        _repository.SetFiles(code);
        await File.WriteAllTextAsync(_repository.TestFile, code);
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
            new AgentPatch
            {
                Attempt = new(1), Status = ToolRunStatus.Completed,
                ChangedFiles = patch == "production code too" ? ["tests/PriceTests.cs", "src/Price.cs"] : ["tests/PriceTests.cs"]
            },
            default);
    }

    private (ModelTrial Trial, GenerationAttemptRepository Attempts) Trial(MadeUpRun build)
    {
        var attempts = new GenerationAttemptRepository(_repository.Db);
        return (new ModelTrial(
            Measurement(build), new AttemptMetricComparisonService(_repository.Db), attempts,
            new AssertionStrengthAnalyzer(AssertionPatternCatalog.ForProject(new ProjectModel())), new UnwatchedCheckout(), _task,
            Candidate(), _runId, Baseline, false, _change,
            attempt => new GenerationAttempt
            {
                CandidateMethodId = _candidateId, AttemptNumber = attempt.Number, StartedAt = DateTime.UtcNow
            }), attempts);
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
            TargetBuildFramework = "net10.0", SolutionFilePath = _repository.SolutionPath, ExampleTest = Hundred,
            TestClass = "PriceTests", TestFileContents = Tests, TestSupportContext = "", TestFramework = "xUnit",
            TestDependencies = "", CoverageGapSummary = ""
        };
    }

    /// <param name="notRun">The lines of the method that no test ran, counted from its first one.</param>
    /// <param name="killed">The mutants that the tests found.</param>
    /// <param name="tests">The tests that ran, and the cases of each. Every case takes 10 ms.</param>
    private async Task AddRunAsync(int id, int methodId, int[] notRun, int[] killed, (string Name, int Cases)[] tests)
    {
        var db = _repository.Db;
        db.TestRuns.Add(new TestRunEntity
        {
            Id = id, RunId = $"run {id}", Success = true,
            ReportRole = id == Baseline ? TestReportRole.RepositoryBaseline : TestReportRole.AttemptMeasurement
        });
        foreach (var (name, cases) in tests)
        {
            var member = await db.Members.AsNoTracking().Where(x => x.Name == name).OrderByDescending(x => x.Id).FirstAsync();
            db.TestResults.AddRange(Enumerable.Range(0, cases).Select(x => new TestResultEntity
            {
                TestRunId = id, MethodId = member.Id, TestId = $"{name} {x}", TestName = $"Shop.Tests.PriceTests.{name}", Outcome = "Passed",
                Duration = TimeSpan.FromMilliseconds(10)
            }));
        }

        db.CoverageReports.Add(new CoverageReportEntity
        {
            Id = id, TestRunId = id, HasUsableCoverage = true, MeasurementPolicyVersion = "coverage-integrity-v1"
        });
        db.MemberCoverages.Add(new MemberCoverageEntity
        {
            Id = id, CoverageReportId = id, MemberId = methodId, AttributionStatus = "Mapped", Name = "Of",
            LinesValid = 4, LinesCovered = 4 - notRun.Length, LineRate = (4 - notRun.Length) / 4.0, FirstLine = 5
        });
        db.CoverageGaps.AddRange(notRun.Select(x => new CoverageGapEntity { MemberCoverageId = id, LineNumber = 5 + x, GapKind = "UncoveredLine" }));
        db.MutationTestingReports.Add(new MutationTestingReportEntity { Id = id, TestRunId = id, RanAllTests = true });
        db.MutantResults.AddRange(new[] { KilledByNegative, KilledByTheGroup, Survives }.Select(x => new MutantResultEntity
        {
            MutationTestingReportId = id, MutantId = x, Status = killed.Contains(x) ? "Killed" : "Survived",
            OtherTestsReached = 0, OtherTestsKilled = 0
        }));
        await db.SaveChangesAsync();
    }

    private async Task AddKillersAsync()
    {
        var db = _repository.Db;
        var results = await db.MutantResults.AsNoTracking().ToDictionaryAsync(x => x.MutantId, x => x.Id);
        var tests = await db.Members.AsNoTracking().Where(x => x.IsTestMember && x.Kind == "method").ToDictionaryAsync(x => x.Name, x => x.Id);
        db.MutantTests.Add(new MutantTestEntity
        {
            MutantResultId = results[KilledByNegative], TestMemberId = tests["Of_Negative"], Killed = true
        });
        foreach (var name in new[] { "Of_Hundred", "Of_One", "Of_One_Again" })
            db.MutantTests.AddRange(
                new MutantTestEntity { MutantResultId = results[KilledByTheGroup], TestMemberId = tests[name], Killed = true },
                new MutantTestEntity { MutantResultId = results[Survives], TestMemberId = tests[name] });
        await db.SaveChangesAsync();
    }

    /// <summary>Gives the analysis the file as the patch left it, as it would read it from the checkout.</summary>
    private sealed class ReadsTheFile(ModelTrial trial, AnalyzedRepository repository) : IPatchTrial<ModelPatch>
    {
        public PatchFeedback? Heard { get; private set; }

        public Task<PatchPlace> StartAsync(PatchAttempt attempt, CancellationToken cancellationToken)
        {
            return trial.StartAsync(attempt, cancellationToken);
        }

        public async Task<PatchFeedback> TryAsync(ModelPatch patch, CancellationToken cancellationToken)
        {
            Assert.Null(patch.Problem);
            repository.SetFiles(await File.ReadAllTextAsync(repository.TestFile, cancellationToken));
            return Heard = await trial.TryAsync(patch, cancellationToken);
        }
    }

    private sealed class MadeUpRun(ReduceTestsTests test, int[] notRun, int[] killed, (string, int)[] tests) : IBuildTestService
    {
        private const int Id = 2;

        public async Task<TestRunModel> BuildTestAsync(BuildTestRunRequest request)
        {
            await test.AddRunAsync(Id, test._candidate.MemberId, notRun, killed, tests);
            return new TestRunModel
            {
                DbId = Id, Success = true,
                Results = [new TestResultModel { TestName = "Shop.Tests.PriceTests.Of_Negative", Outcome = "Passed" }]
            };
        }

        public Task<DockerCompilationValidationResult> ValidateBuildAsync(
            string projectPath, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(DockerCompilationValidationResult.Success(""));
        }
    }
}
