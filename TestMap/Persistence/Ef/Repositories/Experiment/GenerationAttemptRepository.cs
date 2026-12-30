using Microsoft.EntityFrameworkCore;
using TestMap.Models.Configuration.AiProviders;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Mapping.Experiment;

namespace TestMap.Persistence.Ef.Repositories.Experiment;

public class GenerationAttemptRepository
{
    private readonly TestMapDbContext _context;

    public GenerationAttemptRepository(TestMapDbContext context)
    {
        _context = context;
    }

    /// <summary>The attempts that ended. One that stopped halfway has a row too, but no end and no result.</summary>
    public async Task<List<GenerationAttempt>> GetByCandidateMethodIdAsync(int candidateMethodId,
        CancellationToken cancellationToken = default)
    {
        var entities = await _context.GenerationAttempts
            .AsNoTracking()
            .Include(g => g.GenerationSteps)
            .Include(g => g.TestExecution)
            .Where(g => g.CandidateMethodId == candidateMethodId && g.EndTime != null)
            .OrderBy(g => g.StartTime)
            .ToListAsync(cancellationToken);

        return entities.Select(x => x.ToDomain()).ToList();
    }

    public Task<List<GenerationAttempt>> GetByCandidateMethodAsync(int candidateMethodId,
        CancellationToken cancellationToken = default)
    {
        return GetByCandidateMethodIdAsync(candidateMethodId, cancellationToken);
    }

    public async Task<int> InsertAsync(GenerationAttempt attempt, CancellationToken cancellationToken = default)
    {
        var entity = attempt.ToEntity();
        _context.GenerationAttempts.Add(entity);
        await _context.SaveChangesAsync(cancellationToken);
        return entity.Id;
    }

    public async Task BulkInsertAsync(List<GenerationAttempt> attempts, CancellationToken cancellationToken = default)
    {
        var entities = attempts.Select(x => x.ToEntity()).ToList();
        _context.GenerationAttempts.AddRange(entities);
        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateAsync(GenerationAttempt attempt, CancellationToken cancellationToken = default)
    {
        var entity = await _context.GenerationAttempts
            .FirstOrDefaultAsync(g => g.Id == attempt.Id, cancellationToken);

        if (entity == null)
            throw new InvalidOperationException($"Generation attempt '{attempt.Id}' was not found.");

        _context.Entry(entity).CurrentValues.SetValues(attempt.ToEntity());
        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteAsync(int id, CancellationToken cancellationToken = default)
    {
        var entity = await _context.GenerationAttempts.FirstOrDefaultAsync(g => g.Id == id, cancellationToken);
        if (entity != null)
        {
            _context.GenerationAttempts.Remove(entity);
            await _context.SaveChangesAsync(cancellationToken);
        }
    }
}
