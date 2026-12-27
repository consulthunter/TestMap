using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TestMap.Persistence.Ef;

namespace TestMap.UnitTests.Persistence;

/// <summary>
/// Tests for <see cref="TestMapDatabaseInitializer"/>. Verifies that the initializer
/// drives schema creation via migrations on a blank in-memory database.
/// </summary>
public sealed class TestMapDatabaseInitializerTests
{
    /// <summary>
    /// On a completely blank in-memory database, InitializeAsync runs all pending migrations
    /// and produces a schema that includes the core projects table.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task InitializeAsync_OnBlankDatabase_CreatesSchemaViaMigration()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = CreateDbContext(connection);

        var initializer = new TestMapDatabaseInitializer();
        await initializer.InitializeAsync(db);

        Assert.True(await TableExistsAsync(connection, "projects"));
        Assert.True(await TableExistsAsync(connection, "__EFMigrationsHistory"));
        Assert.Empty(await db.Projects.ToListAsync());
    }

    /// <summary>
    /// Calling InitializeAsync twice on the same already-migrated database does not throw.
    /// MigrateAsync is idempotent when all migrations have been applied.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task InitializeAsync_CalledTwice_IsIdempotent()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = CreateDbContext(connection);
        var initializer = new TestMapDatabaseInitializer();

        await initializer.InitializeAsync(db);
        var ex = await Record.ExceptionAsync(() => initializer.InitializeAsync(db));

        Assert.Null(ex);
    }

    /// <summary>
    /// A database whose newest migration is the last one of version 3 is refused, and keeps its tables,
    /// columns and migration history.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task InitializeAsync_OnVersion3Database_RefusesAndChangesNothing()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = CreateDbContext(connection);
        await db.GetService<IMigrator>().MigrateAsync("AddCandidateBaselines");
        var before = await ReadSchemaAsync(connection);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new TestMapDatabaseInitializer().InitializeAsync(db));

        Assert.Contains("was made by TestMap 3", exception.Message);
        Assert.Contains("nothing in it was changed", exception.Message);
        Assert.True(await TableExistsAsync(connection, "candidate_method_risk_scores"));
        Assert.Equal(before, await ReadSchemaAsync(connection));
    }

    /// <summary>
    /// The name the initializer looks for has to be the one of a migration that exists, or every
    /// version 4 database would be refused.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task FirstVersion4Migration_IsTheOneAfterVersion3()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await using var db = CreateDbContext(connection);
        var migrations = db.Database.GetMigrations().ToList();

        var lastOfVersion3 = migrations.FindIndex(id => id.EndsWith("_AddCandidateBaselines"));

        Assert.EndsWith("_" + TestMapDatabaseInitializer.FirstVersion4Migration, migrations[lastOfVersion3 + 1]);
    }

    // ─── Infrastructure ───────────────────────────────────────────────────────

    private static TestMapDbContext CreateDbContext(SqliteConnection connection)
    {
        var options = new DbContextOptionsBuilder<TestMapDbContext>()
            .UseSqlite(connection)
            .Options;
        return new TestMapDbContext(options);
    }

    private static async Task<List<string>> ReadSchemaAsync(SqliteConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT name || ':' || coalesce(sql, '') FROM sqlite_master UNION ALL " +
            "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY 1;";
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync()) rows.Add(reader.GetString(0));
        return rows;
    }

    private static async Task<bool> TableExistsAsync(SqliteConnection connection, string tableName)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name = $tableName;";
        command.Parameters.AddWithValue("$tableName", tableName);
        var result = await command.ExecuteScalarAsync();
        return result != null;
    }
}
