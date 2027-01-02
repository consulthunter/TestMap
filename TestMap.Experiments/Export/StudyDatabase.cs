using Microsoft.Data.Sqlite;
using TestMap.Persistence.Ef;

namespace TestMap.Experiments.Export;

/// <summary>The database of one repository in a study.</summary>
public sealed record StudyDatabase(string Path, string Owner, string Name, string Commit)
{
    public string Repository => $"{Owner}/{Name}@{Commit}";

    /// <param name="outputFolder">Where the databases of the study are, in folders of their own.</param>
    /// <returns>Those of all repositories, in a fixed order. One that TestMap can't read, or two of one commit, are an error.</returns>
    public static async Task<IReadOnlyList<StudyDatabase>> FindAllAsync(
        string outputFolder, CancellationToken cancellationToken = default)
    {
        var paths = Directory.Exists(outputFolder)
            ? Directory.EnumerateFiles(outputFolder, "analysis.db", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList()
            : [];
        if (paths.Count == 0) throw new InvalidOperationException($"There is no analysis.db in '{outputFolder}'.");

        var databases = new List<StudyDatabase>();
        foreach (var path in paths)
        {
            await TestMapDatabaseInitializer.RequireLayoutAsync(path, cancellationToken);
            await using var connection = await OpenAsync(path, cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT owner, repo_name, last_analyzed_commit FROM projects LIMIT 1";
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) continue;

            var database = new StudyDatabase(path, Text(reader, 0), Text(reader, 1), Text(reader, 2));
            if (databases.FirstOrDefault(x => x.Repository == database.Repository) is { } other)
                throw new InvalidOperationException(
                    $"Two databases are of {database.Repository}: '{other.Path}' and '{path}'. Move one of them away.");
            databases.Add(database);
        }

        return databases;
    }

    /// <summary>Opens it so that nothing in it can change.</summary>
    public Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken = default) => OpenAsync(Path, cancellationToken);

    private static async Task<SqliteConnection> OpenAsync(string path, CancellationToken cancellationToken)
    {
        var connection = TestMapDatabaseInitializer.ReadOnlyConnection(path);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static string Text(SqliteDataReader reader, int index) => reader.IsDBNull(index) ? string.Empty : reader.GetString(index);
}
