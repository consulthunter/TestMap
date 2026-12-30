using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Experiment;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Paths;
using TestMap.Services.Experiment.Execution;

namespace TestMap.UnitTests.TestGeneration;

public sealed class CandidateListServiceTests : IDisposable
{
    private const string Repository = "https://github.com/Owner/Repo";
    private const string Commit = "ABC123";
    private const string Id = "M:App.Runner.Run(System.String)";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"testmap-lists-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }

    /// <summary>The list has to mean the same in another database, on a machine with another checkout.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task CreateAsync_ThenReadElsewhere_NamesTheMethodByItsPathAndId()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await using var db = await CreateDbAsync(connection, "/work/one", memberId: 10);

        var saved = await Service(db).CreateAsync(Config(CandidateCohortMode.Create), Repository, Commit, [Method(10)]);

        var file = Assert.Single(Directory.GetFiles(Path.Combine(_folder, "candidate-lists", "study-a")));
        Assert.Equal($"study-a/{Path.GetFileName(file)}", saved.Label);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(file))), saved.Sha256);
        var yaml = await File.ReadAllTextAsync(file);
        Assert.Contains("path: src/App/Runner.cs", yaml);
        Assert.Contains(Id, yaml);
        Assert.DoesNotContain("/work/one", yaml);

        // The other machine has the file in a folder of its own.
        var copy = Path.Combine(_folder, "copied");
        Directory.CreateDirectory(copy);
        File.Copy(file, Path.Combine(copy, Path.GetFileName(file)));
        var config = Config(CandidateCohortMode.Reuse);
        config.CandidateCohort.Folder = copy;
        await using var otherConnection = new SqliteConnection(TestDatabase.WithoutParents);
        await using var otherDb = await CreateDbAsync(otherConnection, "/home/two", memberId: 99);

        var read = await Service(otherDb).ReadAsync(config, Repository, Commit);

        Assert.Equal(saved.Sha256, read.Sha256);
        var listed = Assert.Single(read.List.Methods);
        Assert.Equal(("src/App/Runner.cs", Id), (listed.Path, listed.Id));
        var there = (await ListedMethods.LoadAsync(otherDb, [99], CancellationToken.None))[99];
        Assert.Equal((listed.Path, listed.Id), (there.Path, there.Id));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task CreateAsync_WhenTheFileIsThere_LeavesItAndSaysHowToUseIt()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await using var db = await CreateDbAsync(connection, "/work/one", memberId: 10);
        var service = Service(db);
        var config = Config(CandidateCohortMode.Create);
        service.RequireNoList(config, Repository, Commit);
        var saved = await service.CreateAsync(config, Repository, Commit, [Method(10)]);

        var early = Assert.Throws<InvalidOperationException>(() => service.RequireNoList(config, Repository, Commit));
        var late = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.CreateAsync(config, Repository, Commit, [Method(10)]));

        Assert.Contains("'reuse'", early.Message);
        Assert.Equal(early.Message, late.Message);
        Assert.Equal(saved.Sha256, (await service.ReadAsync(Config(CandidateCohortMode.Reuse), Repository, Commit)).Sha256);
        Assert.Single(Directory.GetFiles(_folder, "*", SearchOption.AllDirectories));

        // Another repository of the same study has its own file.
        service.RequireNoList(config, "https://github.com/Owner/Other", Commit);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("limit", "CandidateLimit is 3 in the list and 4 in this run")]
    [InlineData("coverage", "MaxCoverageThreshold is 0.99 in the list and 0.5 in this run")]
    [InlineData("strategy", "CandidateSelectionStrategy is 'Existing' in the list and 'MetricDrivenImprovement' in this run")]
    [InlineData("provider", null)]
    public async Task ReadAsync_NamesTheSettingThatDiffers(string changed, string? expected)
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await using var db = await CreateDbAsync(connection, "/work/one", memberId: 10);
        await Service(db).CreateAsync(Config(CandidateCohortMode.Create), Repository, Commit, [Method(10)]);
        var config = Config(CandidateCohortMode.Reuse);
        if (changed == "limit") config.CandidateLimit = 4;
        if (changed == "coverage") config.MaxCoverageThreshold = 0.5;
        if (changed == "strategy") config.CandidateSelectionStrategy = TargetSelectionStrategy.MetricDrivenImprovement;
        if (changed == "provider") config.IncludeProviders = ["Anthropic"];

        var read = () => Service(db).ReadAsync(config, Repository, Commit);

        if (expected == null) await read();
        else Assert.Contains(expected, (await Assert.ThrowsAsync<InvalidOperationException>(read)).Message);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task ReadAsync_ForAnotherCommit_SaysWhichFileIsMissing()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await using var db = await CreateDbAsync(connection, "/work/one", memberId: 10);
        await Service(db).CreateAsync(Config(CandidateCohortMode.Create), Repository, Commit, [Method(10)]);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Service(db).ReadAsync(Config(CandidateCohortMode.Reuse), Repository, "def456"));

        Assert.Contains("@def456.yaml", error.Message);
    }

    /// <summary>A file with the right name can still be for something else, and one that was changed by hand can be broken.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("commit: ABC123", "commit: other", "the commit is 'other'")]
    [InlineData("schema_version: 1", "schema_version: 2", "version 2")]
    [InlineData("- path: src/App/Runner.cs", "- path: ''", "a path and an id")]
    [InlineData("methods:", "methodes:", "can't be read")]
    public async Task ReadAsync_FileThatDoesNotFit_IsRefused(string text, string instead, string expected)
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await using var db = await CreateDbAsync(connection, "/work/one", memberId: 10);
        await Service(db).CreateAsync(Config(CandidateCohortMode.Create), Repository, Commit, [Method(10)]);
        var file = Assert.Single(Directory.GetFiles(_folder, "*.yaml", SearchOption.AllDirectories));
        var yaml = await File.ReadAllTextAsync(file);
        Assert.Contains(text, yaml);
        await File.WriteAllTextAsync(file, yaml.Replace(text, instead));

        var error = await Assert.ThrowsAnyAsync<Exception>(
            () => Service(db).ReadAsync(Config(CandidateCohortMode.Reuse), Repository, Commit));

        Assert.Contains(expected, error.Message);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task CreateAsync_MethodWithoutATest_IsRefused()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await using var db = await CreateDbAsync(connection, "/work/one", memberId: 10);
        var method = Method(10);
        method.ExistingTestMemberId = null;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Service(db).CreateAsync(Config(CandidateCohortMode.Create), Repository, Commit, [method]));

        Assert.Contains("no link to a test", error.Message);
        Assert.False(Directory.Exists(_folder));
    }

    /// <summary>A test needs no other test to compare with, and is named like a method.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task CreateAsync_ForATaskThatWorksOnATest_SavesTheTaskAndTheTest()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await using var db = await CreateDbAsync(connection, "/work/one", memberId: 10);
        var config = Config(CandidateCohortMode.Create);
        config.Objective = "ShortenTest";

        var saved = await Service(db).CreateAsync(config, Repository, Commit,
            [new CandidateMethod { TargetKind = TaskTargetKind.Test, TargetName = Id, TargetTestMemberIds = [10], MemberId = 10 }]);

        Assert.Equal("ShortenTest", saved.List.Selection.Objective);
        Assert.Equal(("src/App/Runner.cs", Id), (saved.List.Methods.Single().Path, saved.List.Methods.Single().Id));
        // A run with another task can't use it.
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Service(db).ReadAsync(Config(CandidateCohortMode.Reuse), Repository, Commit));
        Assert.Contains("Objective is 'ShortenTest' in the list and 'TestSuiteExpansion' in this run", error.Message);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(TaskTargetKind.TestGroup)]
    [InlineData(TaskTargetKind.Bug)]
    public async Task CreateAsync_TargetThatAListCannotName_IsRefused(TaskTargetKind kind)
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await using var db = await CreateDbAsync(connection, "/work/one", memberId: 10);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Service(db).CreateAsync(
            Config(CandidateCohortMode.Create), Repository, Commit,
            [new CandidateMethod { TargetKind = kind, TargetName = "one" }]));

        Assert.Contains("can't have 'one'. A list holds methods and tests.", error.Message);
        Assert.False(Directory.Exists(_folder));
    }

    private CandidateListService Service(TestMapDbContext db)
    {
        var config = new TestMapConfig();
        config.RuntimeConfig.FilePaths.OutputDirPath = _folder;
        config.TestingConfig.GenerationConfig.TargetSelection.Strategy = TargetSelectionStrategy.Existing;
        return new CandidateListService(db, config);
    }

    private static ExperimentConfig Config(CandidateCohortMode mode)
    {
        return new ExperimentConfig
        {
            CandidateLimit = 3,
            MaxCoverageThreshold = 0.99,
            CandidateCohort = new CandidateCohortConfig { Id = "study-a", Mode = mode }
        };
    }

    private static CandidateMethod Method(int memberId)
    {
        return new CandidateMethod { MemberId = memberId, ExistingTestMemberId = 20, MethodName = "Run" };
    }

    private static async Task<TestMapDbContext> CreateDbAsync(SqliteConnection connection, string root, int memberId)
    {
        await connection.OpenAsync();
        var db = new TestMapDbContext(
            new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).Options, new RepositoryPaths(root));
        await db.Database.EnsureCreatedAsync();
        db.Files.Add(new FileEntity { Id = 1, FilePath = Path.Combine(root, "src", "App", "Runner.cs") });
        db.Objects.Add(new ObjectEntity { Id = 1, FileId = 1, Name = "Runner", Kind = "class" });
        db.Members.Add(new MemberEntity
            { Id = memberId, ObjectEntityId = 1, Name = "Run", Kind = "method", Signature = Id, ContentHash = "run" });
        await db.SaveChangesAsync();
        return db;
    }
}
