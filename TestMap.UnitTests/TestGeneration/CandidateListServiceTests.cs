using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Experiments.Execution;
using TestMap.Experiments.Tasks;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Experiment;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Paths;
using TestMap.UnitTests.Tasks;

namespace TestMap.UnitTests.TestGeneration;

public sealed class CandidateListServiceTests : IDisposable
{
    private const string Repository = "https://github.com/Owner/Repo";
    private const string Commit = "ABC123";
    private const string RunName = "Experiment_20261230_120000";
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

        var saved = await Service(db).CreateAsync(Config(CandidateCohortMode.Create), Repository, Commit, [Method(10)], RunName);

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
        var listed = Assert.Single(read.List.Candidates);
        Assert.Equal(("src/App/Runner.cs", Id), (listed.Path, listed.Id));
        var there = Assert.Single(await ListedCandidates.LoadAsync(otherDb, [Method(99)], CancellationToken.None));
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
        var saved = await service.CreateAsync(config, Repository, Commit, [Method(10)], RunName);

        var early = Assert.Throws<InvalidOperationException>(() => service.RequireNoList(config, Repository, Commit));
        var late = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.CreateAsync(config, Repository, Commit, [Method(10)], RunName));

        Assert.Contains("'reuse'", early.Message);
        Assert.Equal(early.Message, late.Message);
        Assert.Equal(saved.Sha256, (await service.ReadAsync(Config(CandidateCohortMode.Reuse), Repository, Commit)).Sha256);
        Assert.Single(Directory.GetFiles(_folder, "*", SearchOption.AllDirectories));

        // Another repository of the same study has its own file.
        service.RequireNoList(config, "https://github.com/Owner/Other", Commit);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("task", "Task is 'add-tests' in the list and 'strengthen-test' in this run")]
    [InlineData("limit", "CandidateLimit is 3 in the list and 4 in this run")]
    [InlineData("coverage", "MaxCoverageThreshold is 0.99 in the list and 0.5 in this run")]
    [InlineData("strategy", "CandidateSelectionStrategy is 'Existing' in the list and 'MetricDrivenImprovement' in this run")]
    [InlineData("gaps", "CandidateGaps.Kinds is 'Both' in the list and 'Coverage' in this run")]
    [InlineData("numbers", "CandidateGaps.CoverageMethods is not set in the list and 2 in this run")]
    [InlineData("untested", "CandidateGaps.UntestedMethods is not set in the list and 2 in this run")]
    [InlineData("smells", "CandidateSmells is 'none' in the list and 'eager-test, sleepy-test' in this run")]
    [InlineData("provider", null)]
    public async Task ReadAsync_NamesTheSettingThatDiffers(string changed, string? expected)
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await using var db = await CreateDbAsync(connection, "/work/one", memberId: 10);
        await Service(db).CreateAsync(Config(CandidateCohortMode.Create), Repository, Commit, [Method(10)], RunName);
        var config = Config(CandidateCohortMode.Reuse);
        if (changed == "task") config.Task = new StrengthenTestTask().Name;
        if (changed == "limit") config.CandidateLimit = 4;
        if (changed == "coverage") config.MaxCoverageThreshold = 0.5;
        if (changed == "strategy") config.CandidateSelectionStrategy = TargetSelectionStrategy.MetricDrivenImprovement;
        if (changed == "gaps") config.CandidateGaps.Kinds = GapKinds.Coverage;
        if (changed == "numbers") config.CandidateGaps = new GapSelectionConfig { CoverageMethods = 2, MutationMethods = 1 };
        if (changed == "untested") config.CandidateGaps.UntestedMethods = 2;
        if (changed == "smells") config.CandidateSmells = ["sleepy-test", "Eager-Test"];
        if (changed == "provider") config.IncludeProviders = ["Anthropic"];

        var read = () => Service(db).ReadAsync(config, Repository, Commit);

        if (expected == null) await read();
        else Assert.Contains(expected, (await Assert.ThrowsAsync<InvalidOperationException>(read)).Message);
    }

    /// <summary>A method without a test can be in a list only when it was chosen as one.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(GapGroup.Untested, null)]
    [InlineData(GapGroup.Coverage, "has no link to a test")]
    public async Task CreateAsync_MethodWithoutATest_NeedsTheGroupForIt(GapGroup group, string? expected)
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await using var db = await CreateDbAsync(connection, "/work/one", memberId: 10);
        var method = Method(10);
        (method.ExistingTestMemberId, method.GapGroup) = (null, group);

        var create = () => Service(db).CreateAsync(Config(CandidateCohortMode.Create), Repository, Commit, [method], RunName);

        if (expected == null) Assert.Equal("Untested", Assert.Single((await create()).List.Candidates).Group);
        else Assert.Contains(expected, (await Assert.ThrowsAsync<InvalidOperationException>(create)).Message);
    }

    /// <summary>An experiment whose config names no list has one too, and goes on only with that and the same settings.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("nothing", null)]
    [InlineData("seed", "CandidateCohort.RandomSeed is 20261115 in the list and 7 in this run")]
    [InlineData("numbers", "CandidateGaps.MutationMethods is not set in the list and 1 in this run")]
    [InlineData("kinds", "CandidateGaps.Kinds is 'Both' in the list and 'Mutation' in this run")]
    [InlineData("limit", "CandidateLimit is 3 in the list and 4 in this run")]
    [InlineData("file", "its list was changed after it started")]
    [InlineData("missing", "isn't there any more")]
    public async Task ReadAgainAsync_ExperimentWithoutANamedList_GoesOnWithItsOwn(string changed, string? expected)
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await using var db = await CreateDbAsync(connection, "/work/one", memberId: 10);
        var service = Service(db);
        var config = Config(CandidateCohortMode.Disabled);
        config.CandidateCohort.Id = null;
        CandidateListService.PrepareConfiguration(config);
        var method = Method(10);
        method.GapGroup = GapGroup.Mutation;
        var saved = await service.CreateAsync(config, Repository, Commit, [method], RunName);
        var file = Assert.Single(Directory.GetFiles(_folder, "*.yaml", SearchOption.AllDirectories));

        Assert.StartsWith($"{RunName}/", saved.Label);
        Assert.Equal(nameof(GapGroup.Mutation), Assert.Single(saved.List.Candidates).Group);
        Assert.Contains("gaps: Both", await File.ReadAllTextAsync(file));
        Assert.Equal(CandidateCohortConfig.DefaultRandomSeed, saved.List.Selection.RandomSeed);
        if (changed == "seed") config.CandidateCohort.RandomSeed = 7;
        if (changed == "kinds") config.CandidateGaps.Kinds = GapKinds.Mutation;
        if (changed == "numbers") config.CandidateGaps = new GapSelectionConfig { CoverageMethods = 2, MutationMethods = 1 };
        if (changed == "limit") config.CandidateLimit = 4;
        if (changed == "file") await File.AppendAllTextAsync(file, "\n");
        if (changed == "missing") File.Delete(file);

        var (list, problem) = await service.ReadAgainAsync(config, saved.Label, saved.Sha256);

        if (expected == null) Assert.Equal(saved.Sha256, list!.Sha256);
        else Assert.Contains(expected, problem);
        Assert.Equal(expected == null, problem == null);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task ReadAsync_ForAnotherCommit_SaysWhichFileIsMissing()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await using var db = await CreateDbAsync(connection, "/work/one", memberId: 10);
        await Service(db).CreateAsync(Config(CandidateCohortMode.Create), Repository, Commit, [Method(10)], RunName);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Service(db).ReadAsync(Config(CandidateCohortMode.Reuse), Repository, "def456"));

        Assert.Contains("@def456.yaml", error.Message);
    }

    /// <summary>A file with the right name can still be for something else, and one that was changed by hand can be broken.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("commit: ABC123", "commit: other", "the commit is 'other'")]
    [InlineData("schema_version: 3", "schema_version: 2", "version 2")]
    [InlineData("id: M:App.Runner.Run(System.String)", "id: ''", "each have an id")]
    [InlineData("candidates:", "candidate:", "can't be read")]
    public async Task ReadAsync_FileThatDoesNotFit_IsRefused(string text, string instead, string expected)
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await using var db = await CreateDbAsync(connection, "/work/one", memberId: 10);
        await Service(db).CreateAsync(Config(CandidateCohortMode.Create), Repository, Commit, [Method(10)], RunName);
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
            () => Service(db).CreateAsync(Config(CandidateCohortMode.Create), Repository, Commit, [method], RunName));

        Assert.Contains("no link to a test", error.Message);
        Assert.False(Directory.Exists(_folder));
    }

    private CandidateListService Service(TestMapDbContext db)
    {
        var config = new TestMapConfig();
        config.RuntimeConfig.FilePaths.OutputDirPath = _folder;
        config.TestingConfig.GenerationConfig.TargetSelection.Strategy = TargetSelectionStrategy.Existing;
        return new CandidateListService(db, config, new TaskCatalog(new AddTestsTask(), new StrengthenTestTask()));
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
