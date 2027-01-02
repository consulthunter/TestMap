using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using TestMap.Models.Configuration.Runtime;
using TestMap.Rules;
using TestMap.Services.TestExecution.Images;

namespace TestMap.Services.TestExecution.Collection;

/// <summary>
/// The folder with the saved databases of this machine. Each has a folder of its own, with the database, which nothing writes
/// to any more, and Stryker's reports. <see cref="SavedImageList"/> says which image each belongs to.
/// </summary>
public sealed class CollectedDatabaseFolder(string path)
{
    public const string FolderName = "databases";
    public const string DatabaseFile = "analysis.db";

    /// <summary>The end of the name while something is being written. Such a folder is never used.</summary>
    private const string Unfinished = ".partial";

    /// <summary>An unfinished folder younger than this may belong to a run that is still going.</summary>
    private static readonly TimeSpan UnfinishedAge = TimeSpan.FromDays(1);

    public string Path { get; } = System.IO.Path.GetFullPath(path);

    public static CollectedDatabaseFolder For(FilePathConfig paths)
    {
        return new CollectedDatabaseFolder(string.IsNullOrWhiteSpace(paths.DatabasesDirPath)
            ? System.IO.Path.Combine(System.IO.Path.GetDirectoryName(SavedImageList.For(paths).Path)!, FolderName)
            : paths.DatabasesDirPath);
    }

    public string DatabaseOf(SavedDatabase database)
    {
        return System.IO.Path.Combine(FolderOf(database.Folder), DatabaseFile);
    }

    /// <summary>
    /// Saves a copy of a database that is complete. It gets its name when all of it is there, so an interrupted copy is never
    /// taken for a whole one.
    /// </summary>
    /// <param name="database">The database to copy. Others can have it open.</param>
    public async Task<SavedDatabase> SaveAsync(
        string database, string repository, string commit, string imageId, string collectedWith)
    {
        var savedAt = DateTime.UtcNow;
        var saved = new SavedDatabase
        {
            Folder = string.Create(
                CultureInfo.InvariantCulture,
                $"{repository.Replace('/', '-').ToLowerInvariant()}/{commit[..12]}-{savedAt:yyyyMMdd}T{savedAt:HHmmss}Z-{Guid.NewGuid().ToString("N")[..8]}"),
            ImageId = imageId,
            SavedAtUtc = savedAt.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            CollectedWith = collectedWith
        };
        var folder = FolderOf(saved.Folder);
        var unfinished = folder + Unfinished;
        Directory.CreateDirectory(unfinished);
        try
        {
            var copy = System.IO.Path.Combine(unfinished, DatabaseFile);
            var reports = await CopyDatabaseAsync(database, copy);
            foreach (var report in reports)
                CopyReport(System.IO.Path.GetDirectoryName(database)!, unfinished, report);
            saved = saved with { Sha256 = await HashAsync(copy), SizeBytes = SizeOf(unfinished) };
            File.SetAttributes(copy, FileAttributes.ReadOnly);
            Directory.Move(unfinished, folder);
            return saved;
        }
        catch
        {
            Delete(unfinished);
            throw;
        }
    }

    /// <summary>What a saved database says about itself. It is only read, and SQLite leaves no file beside it.</summary>
    /// <returns>Null when the file is gone or can't be read.</returns>
    public async Task<CollectedResults?> ReadAsync(SavedDatabase database)
    {
        var file = DatabaseOf(database);
        if (!File.Exists(file)) return null;
        var answers = new Dictionary<string, string>();
        try
        {
            await using var connection = Open(new Uri(file).AbsoluteUri + "?immutable=1", SqliteOpenMode.ReadOnly);
            foreach (var row in await ReadAsync(connection, "SELECT question, value FROM environment_records"))
                answers[row[0]] = row[1];
        }
        catch (SqliteException)
        {
            return null;
        }

        return answers.TryGetValue(CollectionRules.CollectionId, out var run) &&
               answers.TryGetValue(CollectionRules.KeyId, out var key)
            ? new CollectedResults(run, CollectionRules.WithImage(key, database.ImageId), answers, string.Empty)
            : null;
    }

    /// <summary>Puts a copy, with Stryker's reports, where a study has its database. The checksum is compared on the way.</summary>
    /// <param name="database">What to copy.</param>
    /// <param name="target">The database of the study. One that is there is replaced, and nobody may have it open.</param>
    /// <exception cref="InvalidDataException">The saved file isn't the one that was saved.</exception>
    public async Task CopyAsync(SavedDatabase database, string target)
    {
        var folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(target))!;
        Directory.CreateDirectory(folder);
        var unfinished = target + Unfinished;
        try
        {
            await using (var source = File.OpenRead(DatabaseOf(database)))
            await using (var copy = File.Create(unfinished))
                await source.CopyToAsync(copy);
            if (await HashAsync(unfinished) != database.Sha256)
                throw new InvalidDataException("the file has changed since it was saved");

            List<string> reports;
            await using (var connection = Open(unfinished, SqliteOpenMode.ReadWrite))
            {
                // As in a database that TestMap makes itself.
                await ReadAsync(connection, "PRAGMA journal_mode = WAL");
                reports = await ReadReportsAsync(connection);
            }

            foreach (var report in reports) CopyReport(FolderOf(database.Folder), folder, report);
            RemoveDatabase(target);
            File.Move(unfinished, target);
        }
        finally
        {
            RemoveDatabase(unfinished);
        }
    }

    /// <summary>Removes a database file, with the two files that SQLite can leave beside it.</summary>
    public static void RemoveDatabase(string database)
    {
        foreach (var file in new[] { database, database + "-wal", database + "-shm" })
            if (File.Exists(file)) File.Delete(file);
    }

    /// <summary>Removes a saved database, whether or not all of it is there.</summary>
    /// <returns>Why it is still there, or null.</returns>
    public string? Remove(SavedDatabase database)
    {
        return Remove(database.Folder);
    }

    public string? Remove(string folder)
    {
        try
        {
            Delete(FolderOf(folder));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    /// <summary>The folders in here that the list doesn't have, and whether each was left behind by a run that ended early.</summary>
    public IReadOnlyList<(string Folder, bool IsLeftBehind)> FindUnlisted(IEnumerable<SavedDatabase> listed)
    {
        if (!Directory.Exists(Path)) return [];
        var known = listed.Select(x => x.Folder).ToHashSet(StringComparer.Ordinal);
        return Directory.EnumerateDirectories(Path)
            .SelectMany(Directory.EnumerateDirectories)
            .Select(x => (Full: x, Folder: System.IO.Path.GetRelativePath(Path, x).Replace('\\', '/')))
            .Where(x => !known.Contains(x.Folder) &&
                        new SavedDatabase { Folder = WithoutEnding(x.Folder) }.HasSafeFolder)
            .Select(x => (x.Folder, x.Folder.EndsWith(Unfinished, StringComparison.Ordinal) &&
                                    Directory.GetLastWriteTimeUtc(x.Full) < DateTime.UtcNow - UnfinishedAge))
            .OrderBy(x => x.Folder, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>The files of a saved database, from its folder, with <c>/</c>.</summary>
    internal IReadOnlyList<string> FilesOf(SavedDatabase database)
    {
        var folder = FolderOf(database.Folder);
        return Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(x => System.IO.Path.GetRelativePath(folder, x).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Takes in a folder that came from somewhere else, and whose content was checked.</summary>
    internal void TakeIn(SavedDatabase database, string from)
    {
        var folder = FolderOf(database.Folder);
        var unfinished = folder + Unfinished;
        Directory.CreateDirectory(unfinished);
        try
        {
            foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                var target = System.IO.Path.Combine(unfinished, System.IO.Path.GetRelativePath(from, file));
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }

            File.SetAttributes(System.IO.Path.Combine(unfinished, DatabaseFile), FileAttributes.ReadOnly);
            Directory.Move(unfinished, folder);
        }
        catch
        {
            Delete(unfinished);
            throw;
        }
    }

    /// <returns>Where Stryker's reports are, from the folder of the database.</returns>
    private static async Task<List<string>> CopyDatabaseAsync(string source, string target)
    {
        // Also what the log of SQLite still holds goes into the copy, and nothing of the database is locked.
        await using (var connection = Open(source, SqliteOpenMode.ReadWrite))
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "VACUUM INTO $target";
            command.Parameters.AddWithValue("$target", target);
            command.CommandTimeout = 0;
            await command.ExecuteNonQueryAsync();
        }

        await using var copy = Open(target, SqliteOpenMode.ReadWrite);
        await ReadAsync(copy, "PRAGMA journal_mode = DELETE");
        var check = await ReadAsync(copy, "PRAGMA quick_check");
        return check is [["ok"]]
            ? await ReadReportsAsync(copy)
            : throw new InvalidDataException("the copy of the database is damaged");
    }

    private static async Task<List<string>> ReadReportsAsync(SqliteConnection connection)
    {
        return (await ReadAsync(
                connection, "SELECT DISTINCT report_path FROM mutation_testing_reports WHERE report_path IS NOT NULL"))
            .Select(x => x[0]).ToList();
    }

    /// <summary>What the mutants need is in the database, so one that is gone is no reason to stop.</summary>
    private static void CopyReport(string from, string to, string report)
    {
        if (!IsReport(report)) return;
        var source = System.IO.Path.Combine(from, report);
        if (!File.Exists(source)) return;
        var target = System.IO.Path.Combine(to, report);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
        File.Copy(source, target, true);
    }

    /// <summary>Whether a path from a database, or from a file of somewhere else, is one that TestMap gives a report.</summary>
    internal static bool IsReport(string path)
    {
        return path.Split('/') is [CollectMutationTestingResultsService.SavedReportsFolder, var run, var file] &&
               IsName(run) && IsName(file) && file.EndsWith(".json.gz", StringComparison.Ordinal);

        static bool IsName(string name)
        {
            return name is not ("" or "." or "..") && name.IndexOfAny(['\\', ':', '\0']) < 0;
        }
    }

    private static SqliteConnection Open(string source, SqliteOpenMode mode)
    {
        // Without the pool, the file is free as soon as this connection ends.
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = source, Mode = mode, Pooling = false }.ConnectionString);
        connection.Open();
        return connection;
    }

    private static async Task<List<string[]>> ReadAsync(SqliteConnection connection, string query)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = query;
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string[]>();
        while (await reader.ReadAsync())
            rows.Add(Enumerable.Range(0, reader.FieldCount).Select(reader.GetString).ToArray());
        return rows;
    }

    internal static async Task<string> HashAsync(string file)
    {
        await using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream));
    }

    private static long SizeOf(string folder)
    {
        return new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(x => x.Length);
    }

    private static string WithoutEnding(string folder)
    {
        return folder.EndsWith(Unfinished, StringComparison.Ordinal) ? folder[..^Unfinished.Length] : folder;
    }

    private string FolderOf(string folder)
    {
        return new SavedDatabase { Folder = WithoutEnding(folder) }.HasSafeFolder
            ? System.IO.Path.Combine(Path, folder)
            : throw new InvalidDataException($"'{folder}' isn't the folder of a saved database.");
    }

    /// <summary>Only for a folder whose name <see cref="FolderOf"/> has checked. Windows removes no file that is read-only.</summary>
    private static void Delete(string folder)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(folder, true);
    }
}
