using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities;
using TestMap.Persistence.Ef.Entities.Coverage;
using TestMap.Persistence.Ef.Entities.MutationTesting;
using TestMap.Persistence.Ef.Entities.Testing;
using TestMap.Services.Experiment.Execution;

namespace TestMap.UnitTests.Experiment.Execution;

public sealed class AttemptMetricComparisonServiceTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public async Task CompareAsync_UsesSameMemberAcrossBaselineAndPostRuns()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        await SeedRunsAsync(db);
        await AddCoverageAsync(db, 10, 77, 0.25, aggregateRate: 0.9);
        await AddCoverageAsync(db, 20, 77, 0.45, aggregateRate: 0.1);
        await AddMutationAsync(db, 10, 55, "Project", 1);
        await AddMutationAsync(db, 20, 60, "Project", 1);

        var result = await new AttemptMetricComparisonService(db).CompareAsync(77, 10, 20);

        Assert.Equal("Paired", result.CoverageStatus);
        Assert.Equal(0.25, result.CoverageBefore);
        Assert.Equal(0.45, result.CoverageAfter);
        Assert.Equal(0.20, result.CoverageDelta!.Value, 8);
        Assert.Equal("Paired", result.MutationStatus);
        Assert.Equal(5, result.MutationScoreDelta);
        Assert.Equal("Complete", result.ImpactStatus);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task CompareAsync_DoesNotSubstituteAggregateCoverageForMissingMemberCoverage()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        await SeedRunsAsync(db);
        await AddCoverageAsync(db, 10, 77, 0.25, aggregateRate: 0.9);
        await AddCoverageAsync(db, 20, 88, 0.45, aggregateRate: 0.7);

        var result = await new AttemptMetricComparisonService(db).CompareAsync(77, 10, 20);

        Assert.Equal("MissingPost", result.CoverageStatus);
        Assert.Null(result.CoverageAfter);
        Assert.Null(result.CoverageDelta);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task CompareAsync_RejectsMutationScoresFromDifferentScopes()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        await SeedRunsAsync(db);
        await AddMutationAsync(db, 10, 55, "Project", 1);
        await AddMutationAsync(db, 20, 80, "Solution", 1);

        var result = await new AttemptMetricComparisonService(db).CompareAsync(77, 10, 20);

        Assert.Equal("ScopeMismatch", result.MutationStatus);
        Assert.Null(result.MutationScoreDelta);
        Assert.Equal("Missing", result.ImpactStatus);
    }

    [Fact]
    public async Task CompareAsync_RejectsCoverageFromDifferentScopes()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        await SeedRunsAsync(db);
        await AddCoverageAsync(db, 10, 77, 0.25, 0.25, 1);
        await AddCoverageAsync(db, 20, 77, 0.50, 0.50, 2);

        var result = await new AttemptMetricComparisonService(db).CompareAsync(77, 10, 20);

        Assert.Equal("ScopeMismatch", result.CoverageStatus);
        Assert.Null(result.CoverageDelta);
    }

    /// <summary>A project that isn't in the database doesn't make two scopes the same.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("SourceProject", "ScopeMismatch")]
    [InlineData("Solution", "Paired")]
    public async Task CompareAsync_WithoutProjects_OnlyPairsReportsOfTheWholeSolution(string scopeKind, string expected)
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        await SeedRunsAsync(db);
        await AddCoverageAsync(db, 10, 77, 0.25, 0.25, scopeKind: scopeKind);
        await AddCoverageAsync(db, 20, 77, 0.50, 0.50, scopeKind: scopeKind);

        Assert.Equal(expected, (await new AttemptMetricComparisonService(db).CompareAsync(77, 10, 20)).CoverageStatus);
    }

    private static async Task<TestMapDbContext> CreateDbAsync(SqliteConnection connection)
    {
        var db = new TestMapDbContext(
            new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    private static async Task SeedRunsAsync(TestMapDbContext db)
    {
        db.Projects.Add(new ProjectEntity { Id = 1, Owner = "owner", RepoName = "repo" });
        db.TestRuns.AddRange(
            new TestRunEntity { Id = 10, RunId = "baseline" },
            new TestRunEntity { Id = 20, RunId = "post" });
        await db.SaveChangesAsync();
    }

    private static async Task AddCoverageAsync(
        TestMapDbContext db,
        int testRunId,
        int memberId,
        double memberRate,
        double aggregateRate,
        int? sourceProjectId = null,
        string scopeKind = "Solution")
    {
        var report = new CoverageReportEntity
        {
            TestRunId = testRunId,
            LineRate = aggregateRate,
            MeasurementPolicyVersion = "coverage-integrity-v1",
            HasUsableCoverage = true,
            CollectionStatus = "Mapped",
            ScopeKind = scopeKind,
            SourceProjectId = sourceProjectId
        };
        db.CoverageReports.Add(report);
        await db.SaveChangesAsync();
        db.MemberCoverages.Add(new MemberCoverageEntity
        {
            CoverageReportId = report.Id,
            MemberId = memberId,
            AttributionStatus = "Mapped",
            LineRate = memberRate
        });
        await db.SaveChangesAsync();
    }

    private static async Task AddMutationAsync(
        TestMapDbContext db,
        int testRunId,
        double score,
        string scopeKind,
        int? sourceProjectId)
    {
        db.MutationTestingReports.Add(new MutationTestingReportEntity
        {
            TestRunId = testRunId,
            MutationScore = score,
            ScopeKind = scopeKind,
            SourceProjectId = sourceProjectId,
            TestProjectId = 3,
            TargetFramework = "net10.0"
        });
        await db.SaveChangesAsync();
    }
}
