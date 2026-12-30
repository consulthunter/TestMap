using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Repositories.Experiment;

namespace TestMap.UnitTests.Persistence;

[Trait("Category", "Unit")]
public sealed class GenerationAttemptRepositoryTests : IAsyncLifetime
{
    private const int Item = 5, Candidate = 1, Source = 10, Test = 20;

    private readonly SqliteConnection _connection = new(TestDatabase.WithoutParents);
    private TestMapDbContext _db = null!;
    private GenerationAttemptRepository _repository = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = new TestMapDbContext(new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        _db.AddRange(
            new CandidateMethodEntity
                { Id = Candidate, CandidateInventory = new CandidateInventoryEntity { SourceMemberId = Source } },
            Link(2, Source + 1), Link(3, Source));
        await _db.SaveChangesAsync();
        _repository = new GenerationAttemptRepository(_db);
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task EndAsync_SavesTheStepsAndTheTestWithTheRowThatWasThere()
    {
        var attempt = new GenerationAttempt
            { CandidateMethodId = Candidate, ExperimentMatrixWorkItemId = Item, AttemptNumber = 1 };
        attempt.Id = await _repository.StartAsync(attempt);
        Assert.Null((await _db.Attempts.AsNoTracking().SingleAsync()).EndedAt);

        attempt.CompletedAt = DateTime.UtcNow;
        attempt.InputTokens = 80;
        attempt.GenerationSteps = [Step(GenerationStepType.Scenario), Step(GenerationStepType.FinalTest)];
        attempt.TestExecution = new Models.Experiment.TestExecution
            { GeneratedTestCode = "[Fact] ...", GeneratedTestMethodName = "Adds", MemberId = Test };
        await _repository.EndAsync(attempt);

        _db.ChangeTracker.Clear();
        var saved = await _db.Attempts.Include(x => x.Steps).Include(x => x.Tests).SingleAsync();
        Assert.Equal(attempt.Id, saved.Id);
        Assert.NotNull(saved.EndedAt);
        Assert.Equal(80, saved.InputTokens);
        Assert.Equal("[Fact] ...", saved.Answer);
        Assert.Equal(["Scenario", "FinalTest"], saved.Steps.OrderBy(x => x.StepOrder).Select(x => x.StepName));
        var test = Assert.Single(saved.Tests);
        Assert.Equal(("Adds", Test, 3), (test.TestName, test.MemberId!.Value, test.SourceTestMappingId!.Value));
        Assert.Equal(attempt.TestExecution.Id, test.Id);
    }

    [Fact]
    public async Task EndAsync_WithoutATest_SavesNone()
    {
        var attempt = new GenerationAttempt
        {
            CandidateMethodId = Candidate, ExperimentMatrixWorkItemId = Item, AttemptNumber = 1,
            CompletedAt = DateTime.UtcNow,
            TestExecution = new Models.Experiment.TestExecution
                { FailureKind = TestFailureKind.Generation, ErrorLogs = "no reply" }
        };

        await _repository.EndAsync(attempt);

        Assert.True(attempt.Id > 0);
        Assert.Empty(await _db.AttemptTests.ToListAsync());
    }

    [Fact]
    public async Task EndAsync_OfAnAttemptThatRuns_IsRefused()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _repository.EndAsync(new GenerationAttempt { CandidateMethodId = Candidate }));
    }

    private static GenerationStep Step(GenerationStepType type)
    {
        return new GenerationStep { StepType = type, Prompt = "p", Response = "r", Success = true };
    }

    private static SourceTestMappingEntity Link(int id, int source)
    {
        return new SourceTestMappingEntity
            { Id = id, SourceMemberId = source, TestMemberId = Test, ResolverVersion = "1" };
    }
}
