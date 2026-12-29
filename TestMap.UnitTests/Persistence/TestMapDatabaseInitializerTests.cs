using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TestMap.Persistence.Ef;

namespace TestMap.UnitTests.Persistence;

/// <summary>
/// Tests for <see cref="TestMapDatabaseInitializer"/>. Verifies that the initializer
/// makes the layout in a new database and refuses one that it didn't make.
/// </summary>
public sealed class TestMapDatabaseInitializerTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("testmap database #1 -").FullName;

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
    /// A database that another TestMap made is refused with a message that says which, and its folder stays as it
    /// was to the byte.
    /// </summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("made by TestMap 3", "20260430213345_InitialCreate", "20261027194534_AddCandidateBaselines")]
    [InlineData("made by an early build of TestMap 4", "20260430213345_InitialCreate",
        "20261227181927_RemoveRiskAndFlakyScoring")]
    [InlineData("wasn't made by TestMap")]
    public async Task InitializeAsync_OnADatabaseItDidNotMake_RefusesAndChangesNothing(
        string expected,
        params string[] migrations)
    {
        var path = await CreateFileAsync(migrations);
        var before = ReadFolder(path);

        var exception = await RefuseAsync(path);

        Assert.Contains(expected, exception.Message);
        Assert.Contains("Nothing in it was changed", exception.Message);
        Assert.Contains(path, exception.Message);
        Assert.Equal(before, ReadFolder(path));
    }

    /// <summary>
    /// SQLite keeps the last changes of a run that was stopped in a file beside the database, and the next
    /// program that may write moves them over. Refusing an old database must not do that either.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task InitializeAsync_OnAVersion3DatabaseOfAStoppedRun_LeavesTheUnsavedPartAlone()
    {
        var original = await CreateFileAsync("20260430213345_InitialCreate");
        await using var running = new SqliteConnection($"Data Source={original};Pooling=False");
        await running.OpenAsync();
        await ExecuteAsync(running, "INSERT INTO projects VALUES (2, 'unsaved');");
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(_folder, "copy")).FullName, "analysis.db");
        File.Copy(original, path);
        File.Copy(original + "-wal", path + "-wal");
        var before = ReadFolder(path).Where(x => !x.EndsWith("-shm")).ToList();
        Assert.Contains(before, x => x.EndsWith("analysis.db-wal"));

        Assert.Contains("made by TestMap 3", (await RefuseAsync(path)).Message);

        Assert.Equal(before, ReadFolder(path).Where(x => !x.EndsWith("-shm")));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task InitializeAsync_OnItsOwnDatabase_OpensItAgain()
    {
        var path = Path.Combine(_folder, "analysis.db");
        for (var run = 0; run < 2; run++)
        {
            await using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
            await using var db = CreateDbContext(connection);
            await new TestMapDatabaseInitializer().InitializeAsync(db);
        }

        Assert.True(File.Exists(path));
    }

    /// <summary>A database of an earlier build of version 4 keeps its rows and loses only the columns nothing uses.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task InitializeAsync_OnAnEarlierVersion4Database_RemovesPromptLabelsAndKeepsTheRows()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = CreateDbContext(connection);
        await db.GetService<IMigrator>().MigrateAsync(TestMapDatabaseInitializer.Version4Layout);
        await ExecuteAsync(connection,
            """
            PRAGMA foreign_keys = OFF;
            INSERT INTO members (id, object_id, name, kind, modifiers, attributes, doc_string, full_string, is_test_member,
                is_generated, test_categories, test_intent, test_metadata_source, test_metadata_prompt_version,
                start_line_number, body_start_position, end_line_number, body_end_position, content_hash)
            VALUES (7, 3, 'Adds', 'method', '[]', '["[Fact]"]', '', 'void Adds() { }', 1, 0, '["PropertyTest"]', 'Tests adds',
                'deterministic', 'v1', 1, 2, 3, 4, 'hash');
            PRAGMA foreign_keys = ON;
            """);

        await new TestMapDatabaseInitializer().InitializeAsync(db);

        var member = await db.Members.SingleAsync();
        Assert.Equal(7, member.Id);
        Assert.Equal(["[Fact]"], member.Attributes);
        Assert.True(member.IsTestMember);
        foreach (var table in new[] { "members", "candidate_methods", "candidate_inventory" })
            Assert.DoesNotContain(await ReadColumnsAsync(connection, table), x =>
                x.Contains("intent") || x.Contains("categories") || x.Contains("test_metadata") ||
                x.Contains("type_construction") || x.Contains("candidate_metadata"));
    }

    /// <summary>The initializer looks for the first migration by its name.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Version4Layout_IsTheFirstMigration()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await using var db = CreateDbContext(connection);

        Assert.EndsWith("_" + TestMapDatabaseInitializer.Version4Layout, db.Database.GetMigrations().First());
    }

    public void Dispose()
    {
        Directory.Delete(_folder, true);
    }

    // ─── Infrastructure ───────────────────────────────────────────────────────

    private static async Task<List<string>> ReadColumnsAsync(SqliteConnection connection, string table)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT name FROM pragma_table_info('{table}');";
        await using var reader = await command.ExecuteReaderAsync();
        var columns = new List<string>();
        while (await reader.ReadAsync()) columns.Add(reader.GetString(0));

        Assert.NotEmpty(columns);
        return columns;
    }

    private async Task<string> CreateFileAsync(params string[] migrations)
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(_folder, "original")).FullName, "analysis.db");
        await using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        await connection.OpenAsync();
        // TestMap's databases are in this mode, in which SQLite keeps files of its own beside them.
        await ExecuteAsync(connection, "PRAGMA journal_mode = WAL;");
        await ExecuteAsync(connection, "CREATE TABLE projects (id INTEGER PRIMARY KEY, name TEXT);");
        await ExecuteAsync(connection, "INSERT INTO projects VALUES (1, 'saved');");
        if (migrations.Length == 0) return path;

        await ExecuteAsync(connection,
            "CREATE TABLE __EFMigrationsHistory (MigrationId TEXT PRIMARY KEY, ProductVersion TEXT NOT NULL);");
        foreach (var migration in migrations)
            await ExecuteAsync(connection, $"INSERT INTO __EFMigrationsHistory VALUES ('{migration}', '10.0.0');");
        return path;
    }

    private static async Task ExecuteAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<InvalidOperationException> RefuseAsync(string path)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        await using var db = CreateDbContext(connection);
        return await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new TestMapDatabaseInitializer().InitializeAsync(db));
    }

    /// <summary>A line for each file beside the database, with a hash of what is in it.</summary>
    private static List<string> ReadFolder(string databasePath)
    {
        return Directory.GetFiles(Path.GetDirectoryName(databasePath)!)
            .Order(StringComparer.Ordinal)
            .Select(x =>
            {
                using var stream = new FileStream(x, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                return $"{Convert.ToHexString(SHA256.HashData(stream))} {Path.GetFileName(x)}";
            })
            .ToList();
    }

    private static TestMapDbContext CreateDbContext(SqliteConnection connection)
    {
        var options = new DbContextOptionsBuilder<TestMapDbContext>()
            .UseSqlite(connection)
            .Options;
        return new TestMapDbContext(options);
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
