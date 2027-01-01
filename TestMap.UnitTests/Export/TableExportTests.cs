using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities;
using TestMap.Persistence.Ef.Entities.Testing;
using TestMap.Services.Experiment.Reporting;
using TestMap.Services.Export;

namespace TestMap.UnitTests.Export;

public sealed class TableExportTests : IDisposable
{
    private const string Code = "void A()\r\n{\n    Say(\"a, b\");\n}";
    private readonly string _folder = Directory.CreateTempSubdirectory("testmap export -").FullName;

    private string Output => Path.Combine(_folder, "Output");
    private string Results => Path.Combine(_folder, "results.csv");
    private string Target => Path.Combine(_folder, "exported");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>The rows of all repositories are in one file, every value comes back as it was, and nothing in the study changes.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task WriteAsync_TwoRepositories_GivesEveryRowWithItsRepository()
    {
        await AddRepositoryAsync("one");
        await AddRepositoryAsync("two");
        var before = Files(_folder);

        var result = await TableExport.WriteAsync(new TableExportRequest(Output, Results, Target));

        Assert.Equal((2, false), (result.Repositories, result.HasResults));
        Assert.Empty(result.MissingFiles);
        Assert.Equal(before, Files(_folder).Where(x => !x.StartsWith(Target, StringComparison.Ordinal)));

        var projects = Read("projects");
        Assert.Equal(["Shop/one@c0mm1t", "Shop/two@c0mm1t"], projects.Select(x => x["repository"]));
        Assert.Equal("", projects[0]["branch"]);

        var runs = Read("test_runs");
        Assert.Equal(["1", "2", "1", "2"], runs.Select(x => x["id"]));
        Assert.Equal(["0.1", "", "0.1", ""], runs.Select(x => x["mutation_score"]));
        Assert.Equal(["1", "0", "1", "0"], runs.Select(x => x["success"]));

        var attempt = Read("attempts")[0];
        Assert.Equal(Code, attempt["answer"]);
        Assert.Equal("", attempt["passed"]);

        using var index = JsonDocument.Parse(File.ReadAllText(Path.Combine(Target, "export.json")));
        Assert.Equal(ExportedTables.Version, index.RootElement.GetProperty("version").GetInt32());
        Assert.Equal(2, index.RootElement.GetProperty("repositories").GetArrayLength());
        Assert.All(index.RootElement.GetProperty("tables").EnumerateArray(), table => Assert.Equal(
            table.GetProperty("rows").GetInt64(), Read(table.GetProperty("name").GetString()!).Count));
    }

    /// <summary>The log of a run that measured an attempt and the folder of an agent are copied, and the results name them there.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task WriteAsync_WithResults_TakesTheFilesOfTheAttempts()
    {
        await AddRepositoryAsync("one");
        var agentFolder = Path.Combine(_folder, "one agent");
        await File.WriteAllTextAsync(
            Results, $"attempt_id,tool_artifact_path,note\na1,{agentFolder},\"x, \"\"y\"\"\"\na2,,\"two\nlines\"\n");
        await File.WriteAllTextAsync(Path.Combine(Output, "project-validation.csv"), "URL\n");

        var result = await TableExport.WriteAsync(new TableExportRequest(Output, Results, Target));

        Assert.True(result.HasResults);
        var runs = Read("test_runs");
        Assert.Equal("", runs[0]["log_path"]);
        Assert.Equal("files/Shop/one/c0mm1t/test_runs/2.log", runs[1]["log_path"]);
        Assert.Equal("the run", await File.ReadAllTextAsync(Path.Combine(Target, runs[1]["log_path"])));

        var exported = Read("attempts")[0]["artifact_path"];
        Assert.Equal("files/Shop/one/c0mm1t/attempts/1", exported);
        Assert.Equal("fix it", await File.ReadAllTextAsync(Path.Combine(Target, exported, "logs", "prompt.md")));
        Assert.Equal(
            $"attempt_id,tool_artifact_path,note\na1,{exported},\"x, \"\"y\"\"\"\na2,,\"two\nlines\"\n",
            await File.ReadAllTextAsync(Path.Combine(Target, "results", "results.csv")));
        Assert.True(File.Exists(Path.Combine(Target, "results", "project-validation.csv")));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task WriteAsync_FilesThatAreGone_AreNamed()
    {
        await AddRepositoryAsync("one");
        Directory.Delete(Path.Combine(_folder, "one agent"), recursive: true);

        var result = await TableExport.WriteAsync(new TableExportRequest(Output, Results, Target));

        Assert.Equal([Path.Combine(_folder, "one agent")], result.MissingFiles);
        Assert.Equal("", Read("attempts")[0]["artifact_path"]);
    }

    /// <summary>What can't be exported gives a reason, and leaves no folder behind.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("target", "exists already")]
    [InlineData("parts", "a run is still going, or was stopped")]
    [InlineData("nothing", "There is no analysis.db")]
    [InlineData("twice", "Two databases are of Shop/one@c0mm1t")]
    [InlineData("other", "wasn't made by TestMap")]
    public async Task WriteAsync_WhatItRefuses(string what, string reason)
    {
        await AddRepositoryAsync("one");
        var database = Path.Combine(Output, "Shop", "one", "c0mm1t", "analysis.db");
        switch (what)
        {
            case "target":
                Directory.CreateDirectory(Target);
                await File.WriteAllTextAsync(Path.Combine(Target, "mine.txt"), "");
                break;
            case "parts":
                var part = Path.Combine(ExperimentResultsWriter.ResolvePartsFolder(Results), "one");
                Directory.CreateDirectory(part);
                await File.WriteAllTextAsync(Path.Combine(part, "attempt.csv"), "");
                break;
            case "nothing":
                File.Delete(database);
                break;
            case "twice":
                Directory.CreateDirectory(Path.Combine(Output, "copy"));
                File.Copy(database, Path.Combine(Output, "copy", "analysis.db"));
                break;
            case "other":
                await using (var db = Open(Path.Combine(Output, "analysis.db")))
                    await db.Database.ExecuteSqlRawAsync("CREATE TABLE things (id INTEGER)");
                break;
        }

        var before = Files(_folder);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => TableExport.WriteAsync(new TableExportRequest(Output, Results, Target)));

        Assert.Contains(reason, error.Message);
        Assert.Equal(before, Files(_folder));

        if (what != "parts") return;
        await TableExport.WriteAsync(new TableExportRequest(Output, Results, Target, Unfinished: true));
        Assert.Contains("\"unfinished\": true", await File.ReadAllTextAsync(Path.Combine(Target, "export.json")));
    }

    /// <summary>A repository with a baseline run and the run of one agent's attempt, each with a log.</summary>
    private async Task AddRepositoryAsync(string name)
    {
        var folder = Path.Combine(Output, "Shop", name, "c0mm1t");
        Directory.CreateDirectory(folder);
        var agentFolder = Path.Combine(_folder, $"{name} agent");
        Directory.CreateDirectory(Path.Combine(agentFolder, "logs"));
        await File.WriteAllTextAsync(Path.Combine(agentFolder, "logs", "prompt.md"), "fix it");
        var log = Path.Combine(_folder, $"{name}.log");
        await File.WriteAllTextAsync(log, "the run");

        await using var db = Open(Path.Combine(folder, "analysis.db"));
        await new TestMapDatabaseInitializer().InitializeAsync(db);
        db.Projects.Add(new ProjectEntity { Owner = "Shop", RepoName = name, LastAnalyzedCommit = "c0mm1t" });
        db.TestRuns.Add(new TestRunEntity { RunId = "baseline", Success = true, MutationScore = 0.1, LogPath = log });
        await db.SaveChangesAsync();
        db.TestRuns.Add(new TestRunEntity { RunId = "attempt", LogPath = log });
        await db.SaveChangesAsync();
        await TestDatabase.AddAttemptsAsync(db);
        await db.Database.ExecuteSqlAsync($"DELETE FROM attempts WHERE id > 1");
        await db.Database.ExecuteSqlAsync(
            $"UPDATE attempts SET answer = {Code}, test_run_id = 2, artifact_path = {agentFolder}");
    }

    private static TestMapDbContext Open(string path) => new(
        new DbContextOptionsBuilder<TestMapDbContext>()
            .UseSqlite($"Data Source={path};Pooling=False;Foreign Keys=False").Options);

    private static List<string> Files(string folder) =>
        Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList();

    private List<Dictionary<string, string>> Read(string table)
    {
        var records = CsvRecords.Split(File.ReadAllText(Path.Combine(Target, "tables", $"{table}.csv")))
            .Select(CsvRecords.Fields).ToList();
        return records.Skip(1)
            .Select(x => records[0].Zip(x).ToDictionary(y => y.First, y => y.Second)).ToList();
    }
}
