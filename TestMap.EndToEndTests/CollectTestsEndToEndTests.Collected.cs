using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TestMap.App;
using TestMap.Execution;
using TestMap.Execution.Steps;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Rules;
using TestMap.Runs;
using TestMap.Services.Experiment.Execution;
using TestMap.Services.TestExecution;
using TestMap.Services.TestExecution.Collection;
using TestMap.Services.TestExecution.Images;
using TestMap.Services.TestGeneration.TargetSelection;
using TestMap.UnitTests.TestExecution.Images;

namespace TestMap.EndToEndTests;

/// <summary>The code analysis is the real one here, on the repository in Fixtures/AnalyzedRepository. Docker is a stand-in.</summary>
public sealed partial class CollectTestsEndToEndTests
{
    /// <summary>What is about a run and not about the code.</summary>
    private static readonly HashSet<string> OtherColumns =
        ["created_at", "analyzed_at_utc", "started_at", "ended_at", "start_time", "run_uid", "database_path", "output_path"];

    /// <summary>
    /// A saved database is used again as long as <see cref="RuleVersions.Analysis"/> is the same. So whatever changes what the
    /// analysis finds needs another version, and this test is how that is noticed.
    /// </summary>
    [Fact]
    [Trait("Category", "EndToEnd")]
    [Trait("Execution", "LocalOnly")]
    public async Task CodeAnalysis_FindsWhatItsVersionStandsFor()
    {
        RegisterMSBuildDefaults();
        var (project, context, provider, _) = await PrepareAsync(WriteAnalyzedRepository);

        await new ProjectPipelineExecutor(context, new RunPipeline(AnalysisSteps(provider))).RunAsync();

        Assert.Empty(context.AnalysisProblems);
        var found = Describe(project.DatabasePath!, false).Replace(project.DirectoryPath!.Replace('\\', '/'), "<repository>");
        var folder = Path.Combine(FindSource(), "TestMap.EndToEndTests", "Fixtures", "CodeAnalysis");
        var file = Path.Combine(folder, $"{RuleVersions.Analysis}.txt");
        if (Environment.GetEnvironmentVariable("TESTMAP_UPDATE_DOCS") == "1" && !File.Exists(file))
        {
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(file, found);
        }

        Assert.True(
            File.Exists(file) && (await File.ReadAllTextAsync(file)).ReplaceLineEndings("\n") == found,
            $"The code analysis finds something else than {file} says. If that is meant, raise RuleVersions.Analysis, delete " +
            "that file and run this test with TESTMAP_UPDATE_DOCS=1 to write the one of the new version. The text in the " +
            $"repository shows what changed. This time it found:\n{found}");
    }

    /// <summary>
    /// The second study analyzes nothing and runs nothing. Its first attempt is then read as it would be right after a
    /// collection, because nothing about it may depend on what the analysis left in memory.
    /// </summary>
    [Fact]
    [Trait("Category", "EndToEnd")]
    [Trait("Execution", "LocalOnly")]
    public async Task SecondStudy_ReadsItsAttemptAsTheFirstOneDoes()
    {
        RegisterMSBuildDefaults();
        var docker = new FakeDocker();
        var root = CreateTemporaryDirectory();
        var repository = Path.Combine(root, "Temp", "TestMap-Example");
        WriteAnalyzedRepository(repository);
        InitializeGitRepository(repository);

        var first = await StartAsync(root, "Study-1", docker);
        await new ProjectPipelineExecutor(first.Context, new RunPipeline(StepsBeforeAnExperiment(first.Provider))).RunAsync();
        Assert.False(first.Context.IsAnalyzed);
        var image = Assert.Single(await SavedImageList.For(first.Project.Config.RuntimeConfig.FilePaths).ReadAsync());
        var saved = CollectedDatabaseFolder.For(first.Project.Config.RuntimeConfig.FilePaths).DatabaseOf(Assert.Single(image.Databases));
        var collected = Describe(saved, true);
        var content = await File.ReadAllBytesAsync(saved);
        await AnalyzeAttemptAsync(first.Provider, first.Project);
        var expected = Describe(first.Project.DatabasePath!, true);
        docker.Calls.Clear();

        var second = await StartAsync(root, "Study-2", docker);
        Assert.NotNull(second.Provider.GetRequiredService<ExperimentRun>());
        await new ProjectPipelineExecutor(second.Context, new RunPipeline(StepsBeforeAnExperiment(second.Provider))).RunAsync();

        Assert.True(second.Context.IsAnalyzed);
        Assert.All(docker.Calls, x => Assert.Contains(x[2], new[] { "image", "ps", "info" }));
        Assert.StartsWith(Path.Combine(root, "Study-2"), second.Project.DatabasePath);
        Assert.Equal(collected, Describe(second.Project.DatabasePath!, true));
        await AnalyzeAttemptAsync(second.Provider, second.Project);
        Assert.Equal(expected, Describe(second.Project.DatabasePath!, true));
        Assert.NotEqual(collected, expected);
        Assert.Equal(content, await File.ReadAllBytesAsync(saved));
    }

    private static void WriteAnalyzedRepository(string path)
    {
        CopyDirectory(Path.Combine(AppContext.BaseDirectory, "Fixtures", "AnalyzedRepository"), path);
    }

    private static IPipelineStep[] AnalysisSteps(IServiceProvider provider)
    {
        return
        [
            provider.GetRequiredService<CloneRepoStep>(),
            provider.GetRequiredService<LoadDatabaseStep>(),
            provider.GetRequiredService<ExtractInfoStep>(),
            provider.GetRequiredService<InsertProjectInfoStep>(),
            provider.GetRequiredService<AnalyzeProjectStep>(),
            provider.GetRequiredService<CollectCodeMetricsStep>(),
            provider.GetRequiredService<CollectTestSmellsStep>()
        ];
    }

    /// <summary>The steps of <see cref="ExperimentRun"/> up to its first attempt.</summary>
    private static IPipelineStep[] StepsBeforeAnExperiment(IServiceProvider provider)
    {
        return
        [
            .. AnalysisSteps(provider)[..3],
            provider.GetRequiredService<FindCollectedDatabaseStep>(),
            .. AnalysisSteps(provider)[3..],
            provider.GetRequiredService<BuildTestForExperimentStep>(),
            provider.GetRequiredService<KeepCollectedDatabaseStep>(),
            provider.GetRequiredService<WriteCollectTestsResultStep>()
        ];
    }

    /// <summary>What an agent's attempt goes through after the agent: its new test is read and linked.</summary>
    private static async Task AnalyzeAttemptAsync(IServiceProvider provider, Models.ProjectModel project)
    {
        var tests = Path.Combine(project.DirectoryPath!, "tests", "WidgetTests.cs");
        var before = await File.ReadAllTextAsync(tests);
        await File.WriteAllTextAsync(tests, before.Replace(
            "    public void Dispose_ClosesIt()",
            "    public void New() { Assert.Equal(0m, new Widget(new OnePrice()).Total()); }\n\n    [Fact]\n    public void Dispose_ClosesIt()"));
        try
        {
            var db = provider.GetRequiredService<TestMapDbContext>();
            var run = new ExperimentRunEntity { Task = "extend" };
            db.ExperimentRuns.Add(run);
            await db.SaveChangesAsync();
            var candidate = new CandidateMethodEntity
            {
                ExperimentRunId = run.Id,
                CandidateInventory = new CandidateInventoryEntity
                {
                    ExperimentRunId = run.Id, SourceMemberId = (await db.Members.SingleAsync(x => x.Name == "Total")).Id
                }
            };
            db.CandidateMethods.Add(candidate);
            await db.SaveChangesAsync();
            var attempt = new AttemptEntity { CandidateMethodId = candidate.Id };
            db.Attempts.Add(attempt);
            await db.SaveChangesAsync();

            var result = await provider.GetRequiredService<IToolPostAttemptAnalysisService>().AnalyzeAsync(
                // It asks for nothing but the project.
                new CandidateMethodContext
                {
                    TestProjectPath = Path.Combine(project.DirectoryPath!, "tests", "A.Tests.csproj"), Method = null!,
                    MethodSignature = "", ContainingClass = "", TestNamespace = "", TestClassName = "", TestFilePath = "",
                    SourceFilePath = "", SourceLocation = null!, SourceProjectPath = "", TargetBuildFramework = "",
                    SolutionFilePath = "", ExampleTest = "", TestClass = "", TestFileContents = "", TestSupportContext = "",
                    TestFramework = "", TestDependencies = "", CoverageGapSummary = ""
                },
                attempt.Id);
            Assert.True(result.Analyzed);
            Assert.Contains("New", (await db.Members.Where(x => x.OriginAttemptId == attempt.Id).ToListAsync()).Select(x => x.Name));
        }
        finally
        {
            await File.WriteAllTextAsync(tests, before);
        }
    }

    /// <summary>
    /// Every row of a database as text, table by table. A link to another row is told by the name or the path of that row,
    /// so that one more row doesn't change all the others.
    /// </summary>
    /// <param name="withIds">Also tells the ids, to compare two copies.</param>
    private static string Describe(string database, bool withIds)
    {
        using var connection = new SqliteConnection($"Data Source={database};Mode=ReadOnly;Pooling=False");
        connection.Open();
        var lines = new List<string>();
        foreach (var table in Read(connection, "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name").Select(x => (string)x["name"]!))
        {
            if (table is "projects" or "__EFMigrationsHistory" or "__EFMigrationsLock" || table.StartsWith("sqlite_")) continue;
            var links = Read(connection, $"PRAGMA foreign_key_list({table})")
                .ToDictionary(x => (string)x["from"]!, x => (string)x["table"]!);
            var rows = Read(connection, $"SELECT * FROM {table}").Select(row => string.Join("; ", row
                    .Where(x => x.Value != null && !OtherColumns.Contains(x.Key) && (withIds || x.Key != "id"))
                    .Select(x => $"{x.Key}={(withIds || !links.TryGetValue(x.Key, out var to) ? Text(x.Value!) : NameOf(to, x.Value!))}")))
                .Order(StringComparer.Ordinal).ToList();
            if (rows.Count > 0) lines.AddRange([$"## {table}", .. rows, ""]);
        }

        return string.Join("\n", lines);

        string NameOf(string table, object id)
        {
            var row = Read(connection, $"SELECT * FROM {table} WHERE id = {id}").Single();
            return Text(row.GetValueOrDefault("signature") ?? row.GetValueOrDefault("name") ?? row.GetValueOrDefault("file_path") ?? table);
        }

        static string Text(object value)
        {
            return Convert.ToString(value, CultureInfo.InvariantCulture)!.ReplaceLineEndings("\n").Replace("\n", "\\n");
        }
    }

    private static List<Dictionary<string, object?>> Read(SqliteConnection connection, string query)
    {
        using var command = connection.CreateCommand();
        command.CommandText = query;
        using var reader = command.ExecuteReader();
        var rows = new List<Dictionary<string, object?>>();
        while (reader.Read())
            rows.Add(Enumerable.Range(0, reader.FieldCount)
                .ToDictionary(reader.GetName, x => reader.IsDBNull(x) ? null : reader.GetValue(x)));
        return rows;
    }

    private static string FindSource()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder != null && !File.Exists(Path.Combine(folder.FullName, "TestMap.slnx"))) folder = folder.Parent;
        return folder?.FullName ?? throw new DirectoryNotFoundException("The source of TestMap isn't above the test.");
    }
}
