using System.Formats.Tar;
using System.IO.Compression;
using Microsoft.Data.Sqlite;
using TestMap.Rules;
using TestMap.Services.StaticAnalysis;
using TestMap.Services.TestExecution.Collection;
using TestMap.Services.TestExecution.Images;

namespace TestMap.UnitTests.TestExecution.Images;

/// <summary>What the commands do with the databases that were collected in an image.</summary>
public sealed partial class SavedImageCommandsTests
{
    private const string Report = "mutation-reports/baseline_1/mutation-1.json.gz";

    [Fact]
    [Trait("Category", "Unit")]
    public async Task List_ShowsTheDatabasesUnderTheirImageAndWhyOneIsNotUsed()
    {
        await SaveAsync(A, B);
        await AddDatabaseAsync(A, "2026-12-01");
        await AddDatabaseAsync(A, "2026-12-02");
        await AddDatabaseAsync(A, "2026-12-03", rules: "x-0");
        await AddDatabaseAsync(A, "2026-12-04", concurrency: 7, imageId: "sha256:before");
        Assert.Null(_databases.Remove(await AddDatabaseAsync(A, "2026-12-05", concurrency: 8)));
        await AddDatabaseAsync(B, "2026-12-06");

        await _commands.ListAsync();

        var lines = _output.ToString().Split('\n').Select(x => x.TrimEnd()).ToList();
        Assert.StartsWith("owner/a", lines[1]);
        Assert.Matches(@"^  database .* 0\.0 MB +2026-12-01 +a newer one was collected with the same$", lines[2]);
        Assert.Matches("2026-12-02 +ready$", lines[3]);
        Assert.Matches("2026-12-03 +from a TestMap with other rules", lines[4]);
        Assert.Matches("2026-12-04 +its image was built again since$", lines[5]);
        Assert.Matches("2026-12-05 +its file is gone$", lines[6]);
        Assert.StartsWith("owner/b", lines[7]);
        Assert.Matches("2026-12-06 +ready$", lines[8]);
        Assert.Contains(lines, x => x.StartsWith("6 databases, ") && x.EndsWith(_databases.Path));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prune_RemovesOnlyTheDatabasesThatNothingUses()
    {
        await SaveAsync(A, B);
        var older = await AddDatabaseAsync(A, "2026-12-01");
        var newer = await AddDatabaseAsync(A, "2026-12-02");
        var otherSetting = await AddDatabaseAsync(A, "2026-12-01", concurrency: 7);
        var otherRules = await AddDatabaseAsync(B, "2026-12-03", rules: "x-0");
        var unlisted = Path.Combine(_databases.Path, "owner-a", $"{CommitA[..12]}-20261201T000000Z-0123abcd");
        var running = unlisted + "1.partial";
        var leftBehind = unlisted + ".partial";
        foreach (var folder in new[] { unlisted, running, leftBehind, Path.Combine(_databases.Path, "mine", "notes") })
        {
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, "x"), "x");
        }

        Directory.SetLastWriteTimeUtc(leftBehind, DateTime.UtcNow.AddDays(-2));

        Assert.True(await _commands.PruneAsync(null, false, false));
        Assert.Contains("0 images, 3 databases and 0 entries of the list would go. Add --yes", _output.ToString());
        Assert.All(new[] { older, newer, otherSetting, otherRules }, x => Assert.True(File.Exists(_databases.DatabaseOf(x))));
        Assert.True(Directory.Exists(leftBehind));

        Assert.True(await _commands.PruneAsync(null, false, true));

        Assert.Equal([newer, otherSetting], (await _list.ReadAsync()).SelectMany(x => x.Databases));
        Assert.All(new[] { newer, otherSetting }, x => Assert.True(File.Exists(_databases.DatabaseOf(x))));
        Assert.All(new[] { older, otherRules }, x => Assert.False(File.Exists(_databases.DatabaseOf(x))));
        Assert.False(Directory.Exists(leftBehind));
        Assert.True(Directory.Exists(unlisted) && Directory.Exists(running));
        Assert.True(Directory.Exists(Path.Combine(_databases.Path, "mine", "notes")));
        Assert.Equal(2, _docker.Images.Count);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Prune_OfAnImage_TakesItsDatabasesOnlyWhenTheImageGoes(bool refuses)
    {
        await SaveAsync(A, B);
        var a = await AddDatabaseAsync(A, "2026-12-01");
        var b = await AddDatabaseAsync(B, "2026-12-01");
        if (refuses) _docker.Refuses = "a container is using it";

        Assert.Equal(!refuses, await _commands.PruneAsync("owner/a", false, true));

        Assert.Equal(refuses ? [a, b] : [b], (await _list.ReadAsync()).SelectMany(x => x.Databases));
        Assert.Equal(refuses, File.Exists(_databases.DatabaseOf(a)));
        Assert.True(File.Exists(_databases.DatabaseOf(b)));
    }

    /// <summary>The image can have another id on the other machine, and its databases are used there all the same.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task ExportAndImport_BringTheDatabasesThatARunCanUse()
    {
        await SaveAsync(A);
        await AddDatabaseAsync(A, "2026-12-01");
        var saved = await AddDatabaseAsync(A, "2026-12-02");
        var (file, configId) = await ExportWithDatabasesAsync();
        _docker.LoadedId = configId;
        var (list, databases) = OtherMachine();

        await new SavedImageCommands(_docker, "desktop-linux", list, databases, _output).ImportAsync(file);

        var image = Assert.Single(await list.ReadAsync());
        var imported = Assert.Single(image.Databases);
        Assert.Equal((configId, configId, saved.Sha256), (image.ImageId, imported.ImageId, imported.Sha256));
        Assert.Equal(saved.Sha256, await CollectedDatabaseFolder.HashAsync(databases.DatabaseOf(imported)));
        Assert.Equal(["analysis.db", Report], databases.FilesOf(imported));
        Assert.True(File.GetAttributes(databases.DatabaseOf(imported)).HasFlag(FileAttributes.ReadOnly));
        Assert.StartsWith($"image={configId}; ", (await databases.ReadAsync(imported))!.Key);

        var study = Path.Combine(_root, "study", "analysis.db");
        await databases.CopyAsync(imported, study);
        Assert.Equal("report", await File.ReadAllTextAsync(Path.Combine(_root, "study", Report)));
        Assert.Equal(["analysis.db", "mutation-reports"], Directory.GetFileSystemEntries(Path.Combine(_root, "study"))
            .Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("a file of its own")]
    [InlineData("a path that leads out")]
    [InlineData("another report")]
    [InlineData("a link")]
    [InlineData("the same file twice")]
    [InlineData("another database")]
    [InlineData("no database")]
    [InlineData("no archive")]
    [InlineData("a folder that isn't one of TestMap's")]
    public async Task Import_WithOtherDatabasesThanTheEntrySays_LoadsNothing(string what)
    {
        await SaveAsync(A);
        var saved = await AddDatabaseAsync(A, "2026-12-01");
        var (file, _) = await ExportWithDatabasesAsync();
        var database = await File.ReadAllBytesAsync(_databases.DatabaseOf(saved));
        List<TarEntry> entries = [SavedArchive.FileEntry($"{saved.Folder}/analysis.db", what == "another database" ? [1] : database)];
        switch (what)
        {
            case "a file of its own":
                entries.Add(SavedArchive.FileEntry($"{saved.Folder}/run.sh", []));
                break;
            case "a path that leads out":
                entries.Add(SavedArchive.FileEntry($"{saved.Folder}/mutation-reports/../x.json.gz", []));
                break;
            case "another report":
                entries.Add(SavedArchive.FileEntry($"{saved.Folder}/mutation-reports/a/b/c.json.gz", []));
                break;
            case "a link":
                entries.Add(new PaxTarEntry(TarEntryType.SymbolicLink, $"{saved.Folder}/{Report}") { LinkName = "/etc/passwd" });
                break;
            case "the same file twice":
                entries.Add(SavedArchive.FileEntry($"{saved.Folder}/analysis.db", [1]));
                break;
            case "no database":
                entries.Clear();
                break;
            case "a folder that isn't one of TestMap's":
                await File.WriteAllTextAsync(
                    file + ".yaml", (await File.ReadAllTextAsync(file + ".yaml")).Replace(saved.Folder, "../elsewhere"));
                break;
        }

        if (what == "no archive") await File.WriteAllTextAsync(file + ".databases.tar.gz", "x");
        else await WriteAsync(file + ".databases.tar.gz", entries);
        var (list, databases) = OtherMachine();

        await Assert.ThrowsAsync<InvalidDataException>(
            () => new SavedImageCommands(_docker, "desktop-linux", list, databases, _output).ImportAsync(file));

        Assert.Empty(_docker.Images);
        Assert.False(Directory.Exists(databases.Path) || File.Exists(list.Path));
    }

    /// <summary>The image is worth having without them.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Import_WithoutTheFileOfTheDatabases_LoadsTheImageAndSaysSo()
    {
        await SaveAsync(A);
        await AddDatabaseAsync(A, "2026-12-01");
        var (file, _) = await ExportWithDatabasesAsync();
        File.Delete(file + ".databases.tar.gz");
        var (list, databases) = OtherMachine();

        await new SavedImageCommands(_docker, "desktop-linux", list, databases, _output).ImportAsync(file);

        Assert.Empty(Assert.Single(await list.ReadAsync()).Databases);
        Assert.Contains("a.tar.databases.tar.gz is missing, so the next experiment collects again.", _output.ToString());
    }

    /// <summary>The image of a commit can be built again. What was collected in the one before isn't lost track of.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task AddingAnImageAgain_KeepsItsDatabasesInTheList()
    {
        await SaveAsync(A);
        var saved = await AddDatabaseAsync(A, "2026-12-01");

        await _list.AddAsync(Entry(A) with { ImageId = "sha256:new" });

        Assert.Equal([saved], Assert.Single(await _list.ReadAsync()).Databases);
        Assert.DoesNotContain("has_safe_folder", await File.ReadAllTextAsync(_list.Path));
        // A run that ends now collected in the image of before.
        Assert.False(await _list.AddDatabaseAsync(A, saved with { Folder = saved.Folder[..^1] + "0" }));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("../databases/867ab17d3141-20261201T000000Z-0123abcd")]
    [InlineData("owner-a/../../x")]
    [InlineData("owner-a")]
    [InlineData("/owner-a/867ab17d3141-20261201T000000Z-0123abcd")]
    [InlineData("")]
    public async Task Folder_ThatTestMapWouldNotGive_IsNeverTouched(string folder)
    {
        var database = new SavedDatabase { Folder = folder, ImageId = "i" };

        Assert.Throws<InvalidDataException>(() => _databases.DatabaseOf(database));
        Assert.Throws<InvalidDataException>(() => _databases.Remove(database));
        await _list.AddAsync(Entry(A) with { Databases = [database] });
        await Assert.ThrowsAsync<InvalidDataException>(() => _list.ReadAsync());
    }

    private (SavedImageList, CollectedDatabaseFolder) OtherMachine()
    {
        _docker.Images.Clear();
        _docker.Calls.Clear();
        return (new SavedImageList(Path.Combine(_root, "other", "images.yaml")),
            new CollectedDatabaseFolder(Path.Combine(_root, "other", "databases")));
    }

    /// <summary>Exports <see cref="A"/>, and puts an archive that can be read in the place of the stand-in's.</summary>
    private async Task<(string File, string ConfigId)> ExportWithDatabasesAsync()
    {
        var file = Path.Combine(_root, "a.tar");
        await _commands.ExportAsync("owner/a", null, null, file);
        var archive = Archive();
        var id = archive.Write(file);
        await File.WriteAllTextAsync(
            file + ".yaml", (await File.ReadAllTextAsync(file + ".yaml")).Replace(_docker.Images[A], id));
        return (file, archive.ConfigId);
    }

    private static async Task WriteAsync(string file, IEnumerable<TarEntry> entries)
    {
        await using var target = File.Create(file);
        await using var compressed = new GZipStream(target, CompressionLevel.Fastest);
        await using var archive = new TarWriter(compressed, TarEntryFormat.Pax);
        foreach (var entry in entries) await archive.WriteEntryAsync(entry);
    }

    /// <summary>Saves a small database that has only what these commands read.</summary>
    private async Task<SavedDatabase> AddDatabaseAsync(
        string image, string savedAt, int concurrency = 4, string? rules = null, string? imageId = null)
    {
        var id = _docker.Images[image];
        var key = CollectionRules.Key(new CollectionInputs
        {
            Image = id, Tools = "stryker 1", StrykerConcurrency = concurrency, Machine = "4 processors", Commit = CommitA, Plan = "p", Assertions = "none",
            CallDepth = 1, Layout = CollectedResultsStore.Layout, Libraries = AnalysisLibraries.Versions
        });
        if (rules != null) key = key.Replace(RuleVersions.Tests, rules);
        var folder = Directory.CreateTempSubdirectory("testmap-collected-").FullName;
        try
        {
            var source = Path.Combine(folder, "analysis.db");
            await using (var connection = new SqliteConnection($"Data Source={source};Pooling=False"))
            {
                await connection.OpenAsync();
                var command = connection.CreateCommand();
                command.CommandText =
                    "CREATE TABLE environment_records (question TEXT, value TEXT);" +
                    "CREATE TABLE mutation_testing_reports (report_path TEXT);" +
                    $"INSERT INTO environment_records VALUES ('{CollectionRules.CollectionId}', 'baseline_1'), " +
                    $"('{CollectionRules.KeyId}', '{key}');" +
                    $"INSERT INTO mutation_testing_reports VALUES ('{Report}'), ('/etc/hostname'), (NULL);";
                await command.ExecuteNonQueryAsync();
            }

            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, Report))!);
            await File.WriteAllTextAsync(Path.Combine(folder, Report), "report");
            var entry = (await _list.ReadAsync()).Single(x => x.Image == image);
            var saved = await _databases.SaveAsync(source, entry.Repository, entry.Commit, id, key);
            saved = saved with { SavedAtUtc = savedAt, ImageId = imageId ?? id };
            Assert.True(await _list.AddDatabaseAsync(image, saved with { ImageId = id }));
            if (imageId == null) return saved;
            await _list.RemoveDatabasesAsync([saved.Folder]);
            await _list.AddAsync(entry with { Databases = [saved] });
            return saved;
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
