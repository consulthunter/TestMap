using Microsoft.EntityFrameworkCore;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Mapping.Experiment;

namespace TestMap.Persistence.Ef.Repositories.Experiment;

public class TestExecutionRepository
{
    private readonly TestMapDbContext _context;

    public TestExecutionRepository(TestMapDbContext context)
    {
        _context = context;
    }

    public async Task<TestExecution?> GetByAttemptIdAsync(int attemptId, CancellationToken cancellationToken = default)
    {
        var entity = await _context.TestExecutions
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.GenerationAttemptId == attemptId, cancellationToken);
        return entity?.ToDomain();
    }

    public Task<TestExecution?> GetByAttemptAsync(int attemptId, CancellationToken cancellationToken = default)
    {
        return GetByAttemptIdAsync(attemptId, cancellationToken);
    }

    public async Task<int> InsertAsync(TestExecution execution, CancellationToken cancellationToken = default)
    {
        var entity = execution.ToEntity();
        _context.TestExecutions.Add(entity);
        await _context.SaveChangesAsync(cancellationToken);
        return entity.Id;
    }

    public async Task UpdateAsync(TestExecution execution, CancellationToken cancellationToken = default)
    {
        _context.ChangeTracker.Clear();

        var entity = await _context.TestExecutions
            .FirstOrDefaultAsync(t => t.Id == execution.Id, cancellationToken);

        if (entity == null)
            throw new InvalidOperationException($"Test execution '{execution.Id}' was not found.");

        _context.Entry(entity).CurrentValues.SetValues(execution.ToEntity());
        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteAsync(int id, CancellationToken cancellationToken = default)
    {
        var entity = await _context.TestExecutions.FirstOrDefaultAsync(t => t.Id == id, cancellationToken);
        if (entity != null)
        {
            _context.TestExecutions.Remove(entity);
            await _context.SaveChangesAsync(cancellationToken);
        }
    }
}

public class ExecutionStatistics
{
    public int TotalExecutions { get; set; }
    public int PassedTests { get; set; }
    public int CompilationErrors { get; set; }
    public int RuntimeErrors { get; set; }
    public int CoverageImprovements { get; set; }
    public double AverageCoverage { get; set; }
    public double AverageExecutionTimeMs { get; set; }
    public double PassRate { get; set; }
}
