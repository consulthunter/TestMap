using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace TestMap.Persistence.Ef;

public sealed class TestMapDatabaseInitializer
{
    /// <summary>
    /// The name of the migration that makes the layout of version 4. While no study uses version 4, a change of the
    /// layout makes this migration anew, with another date in its id. A database whose history lacks the id is older,
    /// and there is no way from the one to the other.
    /// </summary>
    public const string Version4Layout = "Version4Layout";

    /// <summary>The first migration of the builds between version 3 and this layout.</summary>
    private const string FirstEarlyVersion4Migration = "RemoveRiskAndFlakyScoring";

    /// <summary>
    /// Makes the layout in a new database, and applies what a later version 4 adds to an existing one. It can be
    /// called again. A database that TestMap 4 didn't make is refused, and nothing in it changes: it is looked at
    /// through a connection that can only read.
    /// </summary>
    public async Task InitializeAsync(TestMapDbContext db, CancellationToken cancellationToken = default)
    {
        var path = db.Database.GetDbConnection().DataSource;
        if (File.Exists(path)) await RequireLayoutAsync(path, db, cancellationToken);

        await db.Database.MigrateAsync(cancellationToken);
    }

    /// <summary>Checks that a database has the layout of this build. It is only read.</summary>
    /// <exception cref="InvalidOperationException">Another version made it.</exception>
    public static async Task RequireLayoutAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var db = new TestMapDbContext(
            new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite("Data Source=:memory:").Options);
        await RequireLayoutAsync(path, db, cancellationToken);
    }

    /// <summary>A connection that only reads, and leaves no files beside the database.</summary>
    public static SqliteConnection ReadOnlyConnection(string path) =>
        new(new SqliteConnectionStringBuilder
        {
            DataSource = ReadOnlySource(path),
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ConnectionString);

    private static async Task RequireLayoutAsync(string path, TestMapDbContext db, CancellationToken cancellationToken)
    {
        if (await FindRefusalAsync(path, db.Database.GetMigrations().First(), cancellationToken) is { } refusal)
            throw new InvalidOperationException(
                $"{refusal} Nothing in it was changed. Choose another output folder (OutputDirPath) and collect the " +
                $"repository again. The database is '{path}'.");
    }

    /// <returns>Why the database can't be used, or null when it is new or was made with <paramref name="layout"/>.</returns>
    private static async Task<string?> FindRefusalAsync(
        string path, string layout, CancellationToken cancellationToken)
    {
        await using var connection = ReadOnlyConnection(path);
        await connection.OpenAsync(cancellationToken);

        var tables = await ReadAsync(
            connection, "SELECT name FROM sqlite_master WHERE type = 'table'", cancellationToken);
        if (tables.Count == 0) return null;
        if (!tables.Contains("__EFMigrationsHistory")) return "This database wasn't made by TestMap.";

        var migrations = await ReadAsync(
            connection, "SELECT MigrationId FROM __EFMigrationsHistory", cancellationToken);
        if (migrations.Contains(layout)) return null;

        return HasMigration(migrations, Version4Layout) || HasMigration(migrations, FirstEarlyVersion4Migration)
            ? "This database was made by an early build of TestMap 4, before its layout was settled."
            : "This database was made by TestMap 3, which TestMap 4 can't open or convert. TestMap 3 still can.";
    }

    /// <summary>
    /// SQLite puts two files of its own beside a database, even when it only reads, unless it is told that nobody
    /// else uses the file. When the first of them holds something, a run was stopped or is still going, and
    /// SQLite has to read it in the usual way.
    /// </summary>
    private static string ReadOnlySource(string path)
    {
        var unsaved = new FileInfo(path + "-wal");
        return unsaved is { Exists: true, Length: > 0 }
            ? path
            : new Uri(Path.GetFullPath(path)).AbsoluteUri + "?immutable=1";
    }

    private static bool HasMigration(IEnumerable<string> migrations, string name)
    {
        return migrations.Any(id => id.EndsWith("_" + name, StringComparison.Ordinal));
    }

    private static async Task<List<string>> ReadAsync(
        SqliteConnection connection,
        string query,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = query;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<string>();
        while (await reader.ReadAsync(cancellationToken)) values.Add(reader.GetString(0));
        return values;
    }
}
