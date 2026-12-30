using Microsoft.EntityFrameworkCore;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Mapping.Experiment;

namespace TestMap.Persistence.Ef.Repositories.Experiment;

public class GenerationStepRepository
{
    private readonly TestMapDbContext _context;

    public GenerationStepRepository(TestMapDbContext context)
    {
        _context = context;
    }

    public async Task<int> InsertAsync(GenerationStep step, CancellationToken cancellationToken = default)
    {
        var entity = step.ToEntity();
        _context.GenerationSteps.Add(entity);
        await _context.SaveChangesAsync(cancellationToken);
        return entity.Id;
    }

    public async Task BulkInsertAsync(List<GenerationStep> steps, CancellationToken cancellationToken = default)
    {
        var entities = steps.Select(x => x.ToEntity()).ToList();
        _context.GenerationSteps.AddRange(entities);
        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateAsync(GenerationStep step, CancellationToken cancellationToken = default)
    {
        _context.ChangeTracker.Clear();

        var entity = await _context.GenerationSteps
            .FirstOrDefaultAsync(s => s.Id == step.Id, cancellationToken);

        if (entity == null)
            throw new InvalidOperationException($"Generation step '{step.Id}' was not found.");

        _context.Entry(entity).CurrentValues.SetValues(step.ToEntity());
        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteAsync(int id, CancellationToken cancellationToken = default)
    {
        var entity = await _context.GenerationSteps.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (entity != null)
        {
            _context.GenerationSteps.Remove(entity);
            await _context.SaveChangesAsync(cancellationToken);
        }
    }
}
