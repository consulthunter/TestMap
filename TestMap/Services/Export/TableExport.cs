using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TestMap.Persistence.Ef;
using TestMap.Services.Experiment.Reporting;
using TestMap.Services.TestExecution.Collection;

namespace TestMap.Services.Export;

/// <param name="OutputFolder">Where the databases of the study are, in folders of their own.</param>
/// <param name="ResultsPath">The results file of the experiments. It doesn't have to exist: what was only collected has none.</param>
/// <param name="Target">The folder to write. It doesn't exist yet, or is empty.</param>
/// <param name="Unfinished">Also when a run is still going or was stopped. What it wrote so far is exported.</param>
public sealed record TableExportRequest(string OutputFolder, string ResultsPath, string Target, bool Unfinished = false);

/// <param name="MissingFiles">Logs and folders that a database names and that aren't there any more.</param>
public sealed record TableExportResult(int Repositories, long Rows, bool HasResults, IReadOnlyList<string> MissingFiles);

/// <summary>
/// Writes a study as plain tables: one file for each of <see cref="ExportedTables"/>, with the rows of all repositories, the
/// result files, and the logs that they name. Nothing is changed in the study.
/// </summary>
public static class TableExport
{
    public const string IndexFileName = "export.json";
    private const string ArtifactPathColumn = "tool_artifact_path";
    private static readonly UTF8Encoding Utf8 = new(false);

    public static async Task<TableExportResult> WriteAsync(
        TableExportRequest request, CancellationToken cancellationToken = default)
    {
        var target = Path.GetFullPath(request.Target);
        if (File.Exists(target) || (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any()))
            throw new InvalidOperationException($"'{target}' exists already. Choose a folder that doesn't.");

        var unfinished = HasUnjoinedResults(request.ResultsPath);
        if (unfinished && !request.Unfinished)
            throw new InvalidOperationException(
                $"The results in '{request.ResultsPath}' aren't complete: a run is still going, or was stopped. Let it end, or " +
                "start it again. With --unfinished, what is there so far is exported.");

        var databases = await FindDatabasesAsync(request.OutputFolder, cancellationToken);

        // Written beside the target and moved when it is whole, so that a folder with the name is never half an export.
        var folder = $"{target}.{Guid.NewGuid():N}.tmp";
        Directory.CreateDirectory(folder);
        try
        {
            var files = new CopiedFiles(folder);
            var rows = await WriteTablesAsync(folder, databases, files, cancellationToken);
            var results = WriteResults(request, folder, files);
            await WriteIndexAsync(folder, databases, rows, results, unfinished, cancellationToken);

            if (Directory.Exists(target)) Directory.Delete(target);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Directory.Move(folder, target);
            return new TableExportResult(databases.Count, rows.Values.Sum(), results.ContainsKey("attempts"), files.Missing);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    private sealed record Database(string Path, string Owner, string Name, string Commit)
    {
        public string Repository => $"{Owner}/{Name}@{Commit}";
    }

    private static bool HasUnjoinedResults(string resultsPath)
    {
        var folder = ExperimentResultsWriter.ResolvePartsFolder(resultsPath);
        return Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.csv", SearchOption.AllDirectories).Any();
    }

    private static async Task<List<Database>> FindDatabasesAsync(string outputFolder, CancellationToken cancellationToken)
    {
        var paths = Directory.Exists(outputFolder)
            ? Directory.EnumerateFiles(outputFolder, "analysis.db", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList()
            : [];
        if (paths.Count == 0) throw new InvalidOperationException($"There is no analysis.db in '{outputFolder}'.");

        var databases = new List<Database>();
        foreach (var path in paths)
        {
            await TestMapDatabaseInitializer.RequireLayoutAsync(path, cancellationToken);
            await using var connection = await OpenAsync(path, cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT owner, repo_name, last_analyzed_commit FROM projects LIMIT 1";
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) continue;

            var database = new Database(path, Cell(reader, 0), Cell(reader, 1), Cell(reader, 2));
            if (databases.FirstOrDefault(x => x.Repository == database.Repository) is { } other)
                throw new InvalidOperationException(
                    $"Two databases are of {database.Repository}: '{other.Path}' and '{path}'. Move one of them away.");
            databases.Add(database);
        }

        return databases;
    }

    /// <returns>The number of rows of each table.</returns>
    private static async Task<Dictionary<string, long>> WriteTablesAsync(
        string folder, List<Database> databases, CopiedFiles files, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.Combine(folder, "tables"));
        var rows = new Dictionary<string, long>();
        foreach (var table in ExportedTables.All)
        {
            await using var writer = new StreamWriter(Path.Combine(folder, FileOf(table)), append: false, Utf8);
            writer.NewLine = "\n";
            await writer.WriteLineAsync(string.Join(',', table.Columns.Select(x => x.Name).Prepend(ExportedTables.Repository)));
            var count = 0L;
            foreach (var database in databases)
            {
                await using var connection = await OpenAsync(database.Path, cancellationToken);
                await using var command = connection.CreateCommand();
                command.CommandText =
                    $"SELECT {string.Join(", ", table.Columns.Select(x => $"{x.From ?? $"\"{x.Name}\""} AS \"{x.Name}\""))} " +
                    $"FROM \"{table.Name}\" ORDER BY id";
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                var cells = new string[table.Columns.Count + 1];
                cells[0] = Escape(database.Repository);
                while (await reader.ReadAsync(cancellationToken))
                {
                    for (var index = 0; index < table.Columns.Count; index++)
                    {
                        var cell = Cell(reader, index);
                        if (table.Columns[index].IsFile)
                            cell = files.Copy(
                                cell, $"files/{database.Owner}/{database.Name}/{database.Commit}/{table.Name}/{Cell(reader, 0)}");
                        cells[index + 1] = Escape(cell);
                    }

                    await writer.WriteLineAsync(string.Join(',', cells));
                    count++;
                }
            }

            rows[table.Name] = count;
        }

        return rows;
    }

    /// <summary>Copies the result files. The folder of an agent's attempt is named as it is in the export.</summary>
    /// <returns>What each file is, and where.</returns>
    private static Dictionary<string, string> WriteResults(TableExportRequest request, string folder, CopiedFiles files)
    {
        var run = new Models.Experiment.ExperimentRun { ResultsFilePath = request.ResultsPath };
        var results = new Dictionary<string, string>();
        foreach (var (name, source) in new[]
                 {
                     ("attempts", ExperimentResultsWriter.ResolvePath(run)),
                     ("generated_tests", ExperimentResultsWriter.ResolveGeneratedTestsPath(run)),
                     ("test_results", ExperimentResultsWriter.ResolveTestResultsPath(run)),
                     ("project_validation", Path.Combine(request.OutputFolder, CollectTestsResultWriter.FileName))
                 })
        {
            if (!File.Exists(source)) continue;

            Directory.CreateDirectory(Path.Combine(folder, "results"));
            var relative = $"results/{Path.GetFileName(source)}";
            File.WriteAllText(Path.Combine(folder, relative), WithExportedFolders(File.ReadAllText(source), files), Utf8);
            results[name] = relative;
        }

        return results;
    }

    private static string WithExportedFolders(string text, CopiedFiles files)
    {
        var records = CsvRecords.Split(text).ToList();
        var column = records.Count == 0 ? -1 : CsvRecords.Fields(records[0]).IndexOf(ArtifactPathColumn);
        if (column < 0) return text;

        return string.Concat(records.Select(record =>
        {
            var fields = CsvRecords.Fields(record);
            if (fields.Count <= column || files.Find(fields[column]) is not { } exported) return record;

            fields[column] = exported;
            return string.Join(',', fields.Select(Escape)) + "\n";
        }));
    }

    private static async Task WriteIndexAsync(
        string folder, List<Database> databases, Dictionary<string, long> rows, Dictionary<string, string> results,
        bool unfinished, CancellationToken cancellationToken)
    {
        var index = new
        {
            kind = "testmap-tables",
            version = ExportedTables.Version,
            exported_at = DateTime.UtcNow,
            unfinished,
            repositories = databases.Select(x => new
            {
                repository = x.Repository, owner = x.Owner, name = x.Name, commit = x.Commit
            }),
            results,
            tables = ExportedTables.All.Select(table => new
            {
                name = table.Name,
                file = FileOf(table),
                rows = rows[table.Name],
                sha256 = Checksum(Path.Combine(folder, FileOf(table))),
                columns = table.Columns.Select(column =>
                {
                    var type = ExportedColumnTypes.Of(table, column);
                    return new
                    {
                        name = column.Name, type = type.Name, can_be_unknown = type.CanBeUnknown, is_file = column.IsFile
                    };
                })
            })
        };
        await File.WriteAllTextAsync(
            Path.Combine(folder, IndexFileName),
            JsonSerializer.Serialize(index, new JsonSerializerOptions { WriteIndented = true }) + "\n", Utf8, cancellationToken);
    }

    private static string FileOf(ExportedTable table) => $"tables/{table.Name}.csv";

    private static string Checksum(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static async Task<SqliteConnection> OpenAsync(string path, CancellationToken cancellationToken)
    {
        var connection = TestMapDatabaseInitializer.ReadOnlyConnection(path);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static string Cell(SqliteDataReader reader, int index) => reader.GetValue(index) switch
    {
        DBNull => string.Empty,
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        var other => other.ToString() ?? string.Empty
    };

    private static string Escape(string value) =>
        value.AsSpan().IndexOfAny(",\"\r\n") < 0 ? value : $"\"{value.Replace("\"", "\"\"")}\"";

    /// <summary>The logs and folders that are copied into the export.</summary>
    private sealed class CopiedFiles(string folder)
    {
        private readonly Dictionary<string, string> _copied = new(StringComparer.Ordinal);

        public List<string> Missing { get; } = [];

        public string? Find(string source) => _copied.GetValueOrDefault(source);

        /// <returns>Where it is in the export, or nothing when there is nothing to copy.</returns>
        public string Copy(string source, string relative)
        {
            if (source.Length == 0) return string.Empty;

            if (File.Exists(source))
            {
                relative += Path.GetExtension(source);
                CopyFile(source, Path.Combine(folder, relative));
            }
            else if (Directory.Exists(source))
            {
                foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                    CopyFile(file, Path.Combine(folder, relative, Path.GetRelativePath(source, file)));
            }
            else
            {
                Missing.Add(source);
                return string.Empty;
            }

            _copied[source] = relative;
            return relative;
        }

        private static void CopyFile(string source, string target)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target);
        }
    }
}
