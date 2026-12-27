using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Coverage;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Repositories.Experiment;
using TestMap.Services.Experiment.Execution;

namespace TestMap.UnitTests.Persistence;

/// <summary>
/// Tests for <see cref="CandidateMethodRepository"/> using an in-memory SQLite database.
/// Covers insert, experiment-scoped queries, the "unprocessed" filter that checks for the
/// absence of generation attempts, and the update/delete lifecycle.
/// </summary>
public sealed class CandidateMethodRepositoryTests
{
    /// <summary>
    /// InsertAsync persists the candidate method and returns a positive auto-assigned ID.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertAsync_PersistsCandidateMethod_ReturnsPositiveId()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new CandidateMethodRepository(db);
        var expRunId = await InsertExperimentRunAsync(db);

        var id = await repo.InsertAsync(MakeMethod(experimentRunId: expRunId));

        Assert.True(id > 0);
        Assert.Equal(1, await db.CandidateMethods.CountAsync());
    }

    /// <summary>
    /// GetByExperimentRunIdAsync returns only the methods associated with the given
    /// experiment run, sorted alphabetically by source method name.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task GetByExperimentRunIdAsync_ReturnsSortedMethodsForExperiment()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new CandidateMethodRepository(db);
        var expRunId = await InsertExperimentRunAsync(db);
        var otherExpRunId = await InsertExperimentRunAsync(db);

        await repo.InsertAsync(MakeMethod(experimentRunId: expRunId, name: "Zebra"));
        await repo.InsertAsync(MakeMethod(experimentRunId: expRunId, name: "Alpha"));
        await repo.InsertAsync(MakeMethod(experimentRunId: otherExpRunId, name: "OtherExp"));

        var methods = await repo.GetByExperimentRunIdAsync(experimentRunId: expRunId);

        Assert.Equal(2, methods.Count);
        Assert.Equal("Alpha", methods[0].MethodName);
        Assert.Equal("Zebra", methods[1].MethodName);
    }

    /// <summary>
    /// GetUnprocessedAsync returns only methods that have no generation attempts,
    /// filtering out methods that already have at least one attempt recorded.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task GetUnprocessedAsync_ExcludesMethodsWithAttempts()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new CandidateMethodRepository(db);
        var expRunId = await InsertExperimentRunAsync(db);

        var unprocessedId = await repo.InsertAsync(MakeMethod(experimentRunId: expRunId, name: "Unprocessed"));
        var processedId   = await repo.InsertAsync(MakeMethod(experimentRunId: expRunId, name: "Processed"));

        // Add an attempt only for the "processed" method
        db.GenerationAttempts.Add(MakeAttempt(candidateMethodId: processedId));
        await db.SaveChangesAsync();

        var unprocessed = await repo.GetUnprocessedAsync(experimentRunId: expRunId);

        var single = Assert.Single(unprocessed);
        Assert.Equal(unprocessedId, single.Id);
        Assert.Equal("Unprocessed", single.MethodName);
    }

    /// <summary>
    /// UpdateAsync reflects the changed domain object so subsequent reads return the
    /// updated field values.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task UpdateAsync_ModifiesExistingMethod()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new CandidateMethodRepository(db);
        var expRunId = await InsertExperimentRunAsync(db);
        var method = MakeMethod(experimentRunId: expRunId, name: "Original");
        method.Id = await repo.InsertAsync(method);

        method.MethodName = "Renamed";
        await repo.UpdateAsync(method);

        var updated = await repo.GetByIdAsync(method.Id);
        Assert.NotNull(updated);
        Assert.Equal("Renamed", updated!.MethodName);
    }

    /// <summary>
    /// DeleteAsync removes the method so subsequent reads return null and the table is empty.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task DeleteAsync_RemovesMethod()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new CandidateMethodRepository(db);
        var expRunId = await InsertExperimentRunAsync(db);
        var id = await repo.InsertAsync(MakeMethod(experimentRunId: expRunId));

        await repo.DeleteAsync(id);

        Assert.Null(await repo.GetByIdAsync(id));
        Assert.Equal(0, await db.CandidateMethods.CountAsync());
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
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new CandidateMethodRepository(db);
        var firstRun = await InsertExperimentRunAsync(db);
        var laterRun = await InsertExperimentRunAsync(db);
        var zebra = await repo.InsertAsync(MakeMethod(firstRun, "Zebra"));
        await repo.InsertAsync(MakeMethod(firstRun, "NeverStarted"));
        var other = await repo.InsertAsync(MakeMethod(laterRun, "Reselected"));
        await InsertWorkItemAsync(db, laterRun, other, "1|owner/repo|abc|TestSuiteExpansion|source-member:9|x");
        await InsertWorkItemAsync(db, firstRun, zebra, "tool|1|owner/repo|abc|TestSuiteExpansion|source-member:100|x");

        var candidates = await repo.GetForResumeGroupAsync(1, Prefixes("1"));

        Assert.Equal(["Zebra", "NeverStarted"], candidates.Select(x => x.MethodName));
    }

    /// <summary>
    /// Nothing is reused from another group, commit, or project, so those runs select afresh.
    /// </summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(1, "1", "abc", 1)]
    [InlineData(1, "10", "abc", 0)]
    [InlineData(1, "2", "abc", 0)]
    [InlineData(1, "1", "def", 0)]
    [InlineData(2, "1", "abc", 0)]
    public async Task GetForResumeGroupAsync_MatchesOnlyTheSameGroupCommitAndProject(
        int projectId, string group, string commit, int expected)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new CandidateMethodRepository(db);
        var run = await InsertExperimentRunAsync(db);
        var candidate = await repo.InsertAsync(MakeMethod(run));
        await InsertWorkItemAsync(db, run, candidate, "1|owner/repo|abc|TestSuiteExpansion|source-member:100|x");

        var candidates = await repo.GetForResumeGroupAsync(projectId, Prefixes(group, commit));

        Assert.Equal(expected, candidates.Count);
    }

    /// <summary>
    /// Complexity is reported with every result row but not stored on the candidate, so it comes
    /// back from the repository baseline and not from an attempt's own measurement.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task GetForResumeGroupAsync_RestoresComplexityFromRepositoryBaseline()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new CandidateMethodRepository(db);
        var run = await InsertExperimentRunAsync(db);
        var candidate = await repo.InsertAsync(MakeMethod(run));
        await InsertWorkItemAsync(db, run, candidate, "1|owner/repo|abc|TestSuiteExpansion|source-member:100|x");
        await InsertCoverageAsync(db, TestReportRole.AttemptMeasurement, complexity: 99);
        await InsertCoverageAsync(db, TestReportRole.RepositoryBaseline, complexity: 7);

        var single = Assert.Single(await repo.GetForResumeGroupAsync(1, Prefixes("1")));

        Assert.Equal(7, single.ComplexityScore);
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

    private static async Task InsertCoverageAsync(TestMapDbContext db, string role, int complexity)
    {
        var report = new CoverageReportEntity { ProjectId = 1, ReportRole = role, HasUsableCoverage = true };
        db.CoverageReports.Add(report);
        await db.SaveChangesAsync();
        db.MemberCoverages.Add(new MemberCoverageEntity
        {
            CoverageReportId = report.Id,
            MemberId = 100,
            Name = "Calculate",
            AttributionStatus = "Mapped",
            Complexity = complexity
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
            ProjectId = 1,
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

    private static CandidateMethod MakeMethod(int experimentRunId, string name = "Calculate") => new()
    {
        ExperimentRunId = experimentRunId,
        MemberId = 100,
        MethodName = name,
        Signature = $"public void {name}()"
    };

    private static GenerationAttemptEntity MakeAttempt(int candidateMethodId) => new()
    {
        CandidateMethodId = candidateMethodId,
        ProviderName = "OpenAi",
        ModelName = "gpt-4o",
        Strategy = string.Empty,
        BudgetMode = "PassAt1",
        Objective = "TestSuiteExpansion",
        GenerationApproach = "MetricsDriven",
        ContextMode = "ChainedHistory",
        StartTime = DateTime.UtcNow,
        Status = "Completed",
        FailureKind = "None",
        FailureStage = string.Empty,
        FailureCategory = string.Empty,
        ErrorMessage = string.Empty,
        StepConfigJson = string.Empty,
        EffectiveProfileJson = string.Empty,
        EffectiveProfileHash = string.Empty,
        RuleDecisionSnapshotJson = string.Empty,
        MetricsPath = string.Empty,
        AblationVariantId = string.Empty
    };
}
