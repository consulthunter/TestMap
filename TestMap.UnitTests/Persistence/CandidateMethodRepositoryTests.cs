using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Repositories.Experiment;
using TestMap.Services.Experiment.Execution;
using TestMap.Persistence.Ef.Mapping.Experiment;

namespace TestMap.UnitTests.Persistence;

/// <summary>
/// Tests for <see cref="CandidateMethodRepository"/> using an in-memory SQLite database.
/// Covers what a chosen method knows through its selection, and which methods a resumed run works on.
/// </summary>
public sealed class CandidateMethodRepositoryTests
{
    /// <summary>A chosen method is read back with everything that its selection knows about it.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertAsync_SavesOnlyTheLinkToTheSelection()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var run = await InsertExperimentRunAsync(db);
        var selected = Assert.Single(await new CandidateInventoryRepository(db).SaveSelectionAsync(run,
        [
            new CandidateInventoryItem
            {
                SourceMemberId = 100, ExistingTestMemberId = 200, SourceMethodName = "Calculate",
                SourceMethodSignature = "public int Calculate()", ExistingTestMethodName = "Calculate_Works",
                InitialCoverage = 0.4, ComplexityScore = 7, MetricDrivenScore = 55, ExpectedMetricDelta = 0.2,
                MetricGuardrailStatus = "passed", MetricSelectionReason = "metric=x",
                TestState = CandidateTestState.NeedsTestExtension,
                RecommendedAction = CandidateActionKind.ExtendExistingTestSuite, TestStateReason = "gaps"
            }
        ]));

        var id = await new CandidateMethodRepository(db).InsertAsync(
            new CandidateMethod { ExperimentRunId = run, CandidateInventoryId = selected.Id });

        var read = (await db.CandidateMethods.AsNoTracking().Include(x => x.CandidateInventory).SingleAsync()).ToDomain();
        Assert.Equal((id, run, 100, (int?)200), (read.Id, read.ExperimentRunId, read.MemberId, read.ExistingTestMemberId));
        Assert.Equal(
            ("Calculate", "public int Calculate()", "Calculate_Works", 0.4, 7.0),
            (read.MethodName, read.Signature, read.ExistingTestMethodName, read.BaselineCoverage, read.ComplexityScore));
        Assert.Equal(
            (55.0, 0.2, "passed", "metric=x"),
            (read.MetricDrivenScore, read.ExpectedMetricDelta, read.MetricGuardrailStatus, read.MetricSelectionReason));
        Assert.Equal(
            (CandidateTestState.NeedsTestExtension, CandidateActionKind.ExtendExistingTestSuite, "gaps"),
            (read.TestState, read.RecommendedAction, read.TestStateReason));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertAsync_MethodThatNoSelectionLookedAt_IsRefused()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);

        await Assert.ThrowsAsync<InvalidOperationException>(() => new CandidateMethodRepository(db).InsertAsync(
            new CandidateMethod { ExperimentRunId = 1, MethodName = "Calculate" }));
    }

    /// <summary>
    /// A resumed run continues with every candidate its group chose, in the order the first run
    /// worked through them, including candidates that run never reached. A later run in the group
    /// that picked a different candidate does not replace them.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task GetForResumeGroupAsync_ReturnsFirstRunsCandidatesInOrder()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new CandidateMethodRepository(db);
        var firstRun = await InsertExperimentRunAsync(db);
        var laterRun = await InsertExperimentRunAsync(db);
        var zebra = await TestDatabase.AddCandidateAsync(db, firstRun, 100, "Zebra");
        await TestDatabase.AddCandidateAsync(db, firstRun, 101, "NeverStarted");
        var other = await TestDatabase.AddCandidateAsync(db, laterRun, 102, "Reselected");
        await InsertWorkItemAsync(db, laterRun, other, "1|owner/repo|abc|TestSuiteExpansion|source-member:9|x");
        await InsertWorkItemAsync(db, firstRun, zebra, "tool|1|owner/repo|abc|TestSuiteExpansion|source-member:100|x");

        var candidates = await repo.GetForResumeGroupAsync(Prefixes("1"));

        Assert.Equal(["Zebra", "NeverStarted"], candidates.Select(x => x.MethodName));
    }

    /// <summary>
    /// Nothing is reused from another group or commit, so those runs select afresh.
    /// </summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("1", "abc", 1)]
    [InlineData("10", "abc", 0)]
    [InlineData("2", "abc", 0)]
    [InlineData("1", "def", 0)]
    public async Task GetForResumeGroupAsync_MatchesOnlyTheSameGroupAndCommit(
        string group, string commit, int expected)
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new CandidateMethodRepository(db);
        var run = await InsertExperimentRunAsync(db);
        var candidate = await TestDatabase.AddCandidateAsync(db, run, 100, "Calculate");
        await InsertWorkItemAsync(db, run, candidate, "1|owner/repo|abc|TestSuiteExpansion|source-member:100|x");

        var candidates = await repo.GetForResumeGroupAsync(Prefixes(group, commit));

        Assert.Equal(expected, candidates.Count);
    }

    // ─── Infrastructure ───────────────────────────────────────────────────────

    private static IReadOnlyList<string> Prefixes(string group, string commit = "abc") =>
        ExperimentResumeService.BuildResumeGroupKeyPrefixes(
            group, "owner/repo", commit, TestGenerationObjective.TestSuiteExpansion);

    private static async Task InsertWorkItemAsync(TestMapDbContext db, int runId, int candidateId, string stableKey)
    {
        db.ExperimentMatrixWorkItems.Add(new ExperimentMatrixWorkItemEntity
        {
            ExperimentRunId = runId,
            CandidateMethodId = candidateId,
            MemberId = 100,
            StableKey = stableKey,
            Status = ExperimentMatrixWorkItemStatus.Completed,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private static async Task<TestMapDbContext> CreateDbAsync(SqliteConnection connection)
    {
        var db = new TestMapDbContext(
            new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    private static async Task<int> InsertExperimentRunAsync(TestMapDbContext db)
    {
        var run = new ExperimentRunEntity
        {
            StartTime = DateTime.UtcNow,
            Objective = "TestSuiteExpansion",
            CandidateSelectionStrategy = "Existing",
            Configuration = "{}",
            ResultsFilePath = string.Empty,
            Status = "Running"
        };
        db.ExperimentRuns.Add(run);
        await db.SaveChangesAsync();
        return run.Id;
    }
}
