using Microsoft.EntityFrameworkCore;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Mapping.Experiment;

namespace TestMap.Persistence.Ef.Repositories.Experiment;

/// <summary>Saves the attempts of models.</summary>
public class GenerationAttemptRepository
{
    private readonly TestMapDbContext _context;

    public GenerationAttemptRepository(TestMapDbContext context)
    {
        _context = context;
    }

    /// <summary>Gives an attempt that starts its row, because what its test adds to the code is saved under its id.</summary>
    public async Task<int> StartAsync(GenerationAttempt attempt, CancellationToken cancellationToken = default)
    {
        var entity = attempt.ToEntity();
        _context.Attempts.Add(entity);
        await _context.SaveChangesAsync(cancellationToken);
        return entity.Id;
    }

    /// <summary>Saves how an attempt ended, with its steps, its checks and its test. All of it is saved or nothing.</summary>
    public async Task EndAsync(GenerationAttempt attempt, CancellationToken cancellationToken = default)
    {
        if (attempt.CompletedAt == null)
            throw new InvalidOperationException($"Attempt {attempt.Id} has not ended.");

        if (attempt.Id == 0) attempt.Id = await StartAsync(attempt, cancellationToken);

        var entity = await _context.Attempts.FirstAsync(x => x.Id == attempt.Id, cancellationToken);
        _context.Entry(entity).CurrentValues.SetValues(attempt.ToEntity());
        _context.AttemptSteps.AddRange(attempt.GenerationSteps.Select(x => x.ToEntity(attempt.Id)));
        _context.AttemptChecks.AddRange(attempt.Checks.Select(x => x.ToEntity(attempt.Id)));
        var test = await CreateTestAsync(attempt, cancellationToken);
        if (test != null) _context.AttemptTests.Add(test);
        await _context.SaveChangesAsync(cancellationToken);
        if (test != null) attempt.TestExecution!.Id = test.Id;
    }

    private async Task<AttemptTestEntity?> CreateTestAsync(
        GenerationAttempt attempt, CancellationToken cancellationToken)
    {
        if (attempt.TestExecution is not { } execution || string.IsNullOrWhiteSpace(execution.GeneratedTestCode))
            return null;

        var links = execution.MemberId is { } member
            ? await AttemptTestLinks.FindAsync(_context, attempt.CandidateMethodId, [member], cancellationToken)
            : null;
        return new AttemptTestEntity
        {
            AttemptId = attempt.Id,
            TestName = execution.GeneratedTestMethodName ?? string.Empty,
            MemberId = execution.MemberId,
            SourceTestMappingId = links?.Values.Cast<int?>().SingleOrDefault()
        };
    }
}
