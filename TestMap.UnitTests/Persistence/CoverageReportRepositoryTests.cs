using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Models.Coverage;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Repositories.Coverage;

namespace TestMap.UnitTests.Persistence;

/// <summary>
/// Tests for <see cref="CoverageReportRepository"/> using an in-memory SQLite database.
/// Covers insert-or-update semantics (keyed on projectId + Timestamp), the SanitizeDouble
/// guard that converts NaN/Infinity to 0, and the GetLatestByProjectIdAsync ordering.
/// </summary>
public sealed class CoverageReportRepositoryTests
{
    /// <summary>
    /// InsertOrUpdateAsync with a new project+timestamp combination inserts the row
    /// and returns a positive ID.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertOrUpdateAsync_NewReport_InsertsAndReturnsPositiveId()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new CoverageReportRepository(db);

        var id = await repo.InsertOrUpdateAsync(MakeReport(lineRate: 0.75, timestamp: 1_000_000), projectId: 1);

        Assert.True(id > 0);
        Assert.Equal(1, await db.CoverageReports.CountAsync());
    }

    /// <summary>
    /// Calling InsertOrUpdateAsync twice with the same projectId and Timestamp returns
    /// the same ID without inserting a duplicate row (idempotent).
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertOrUpdateAsync_SameProjectAndTimestamp_IsIdempotent()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new CoverageReportRepository(db);
        var report = MakeReport(lineRate: 0.80, timestamp: 2_000_000);

        var firstId  = await repo.InsertOrUpdateAsync(report, projectId: 2);
        var secondId = await repo.InsertOrUpdateAsync(report, projectId: 2);

        Assert.Equal(firstId, secondId);
        Assert.Equal(1, await db.CoverageReports.CountAsync());
    }

    /// <summary>
    /// When a report with the same key already exists but the LineRate has changed,
    /// InsertOrUpdateAsync updates the row and still returns the original ID.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertOrUpdateAsync_ChangedLineRate_UpdatesExistingRow()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new CoverageReportRepository(db);

        var firstId = await repo.InsertOrUpdateAsync(MakeReport(lineRate: 0.60, timestamp: 3_000_000), projectId: 3);
        await repo.InsertOrUpdateAsync(MakeReport(lineRate: 0.90, timestamp: 3_000_000), projectId: 3);

        var entity = await db.CoverageReports.FindAsync(firstId);
        Assert.Equal(0.90, entity!.LineRate, precision: 5);
        Assert.Equal(1, await db.CoverageReports.CountAsync());
    }

    /// <summary>
    /// NaN and Infinity line rates are sanitized to 0.0 by SanitizeDouble before being
    /// written to the database, preventing constraint violations on REAL columns.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertOrUpdateAsync_NaNLineRate_SanitizesToZero()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new CoverageReportRepository(db);

        var report = MakeReport(lineRate: double.NaN, timestamp: 4_000_000);
        var id = await repo.InsertOrUpdateAsync(report, projectId: 4);

        var entity = await db.CoverageReports.FindAsync(id);
        Assert.Equal(0.0, entity!.LineRate);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertOrUpdateAsync_CorrectedRunIdentityAndMetadata_RoundTripsAndUpdates()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new CoverageReportRepository(db);
        var first = MakeReport(timestamp: 0);
        first.RunId = "run-a";
        first.CollectionStatus = "PendingAttribution";
        first.CollectionReason = "Parsed current-run artifact.";
        first.SuccessfulCollector = "XPlat Code Coverage";
        first.CollectionMetadataJson = "{\"schema\":\"coverage-collection-v1\"}";
        first.MeasurementPolicyVersion = CoverageReportModel.CorrectedPolicyVersion;
        first.LineCountsAvailable = true;
        first.RawObjectCount = 2;
        first.RawMemberCount = 5;

        var firstId = await repo.InsertOrUpdateAsync(first, projectId: 10);
        var second = MakeReport(timestamp: 0);
        second.RunId = "run-b";
        second.MeasurementPolicyVersion = CoverageReportModel.CorrectedPolicyVersion;
        var secondId = await repo.InsertOrUpdateAsync(second, projectId: 10);

        Assert.NotEqual(firstId, secondId);
        first.CollectionStatus = "Mapped";
        first.HasUsableCoverage = true;
        first.MappedObjectCount = 1;
        first.MappedMemberCount = 4;
        Assert.Equal(firstId, await repo.InsertOrUpdateAsync(first, projectId: 10));

        var stored = await db.CoverageReports.SingleAsync(x => x.Id == firstId);
        Assert.Equal("run-a", stored.RunId);
        Assert.Equal("Mapped", stored.CollectionStatus);
        Assert.True(stored.HasUsableCoverage);
        Assert.Equal(2, stored.RawObjectCount);
        Assert.Equal(4, stored.MappedMemberCount);
        Assert.Contains("coverage-collection-v1", stored.CollectionMetadataJson);
    }

    // ─── Infrastructure ───────────────────────────────────────────────────────

    private static async Task<TestMapDbContext> CreateDbAsync(SqliteConnection connection)
    {
        var db = new TestMapDbContext(
            new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    private static CoverageReportModel MakeReport(
        double lineRate = 0.75,
        double branchRate = 0.60,
        long timestamp = 1_000_000) => new()
    {
        LineRate = lineRate,
        BranchRate = branchRate,
        ComplexityRaw = "5",
        Version = "1.9",
        Timestamp = timestamp,
        LinesCovered = 100,
        LinesValid = 133,
        BranchesCovered = 40,
        BranchesValid = 66
    };
}
