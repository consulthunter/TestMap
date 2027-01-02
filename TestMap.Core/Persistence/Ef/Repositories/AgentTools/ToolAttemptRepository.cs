using Microsoft.EntityFrameworkCore;
using TestMap.Models.AgentTools;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Mapping.Experiment;
using TestMap.Persistence.Ef.Repositories.Experiment;

namespace TestMap.Persistence.Ef.Repositories.AgentTools;

/// <summary>Saves the attempts of agents.</summary>
public class ToolAttemptRepository
{
    private readonly TestMapDbContext _context;

    public ToolAttemptRepository(TestMapDbContext context) => _context = context;

    /// <summary>Inserts a new attempt and returns the auto-assigned id.</summary>
    public async Task<int> InsertAsync(ToolAttempt attempt, CancellationToken ct = default)
    {
        var entity = attempt.ToEntity();
        _context.Attempts.Add(entity);
        await _context.SaveChangesAsync(ct);
        return entity.Id;
    }

    /// <summary>Updates only the status column for the given attempt id.</summary>
    public async Task UpdateStatusAsync(
        int id,
        ToolRunStatus status,
        CancellationToken ct = default)
    {
        var entity = await _context.Attempts.FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new InvalidOperationException($"Attempt {id} not found.");
        entity.Status = status.ToString();
        await _context.SaveChangesAsync(ct);
    }

    /// <summary>Full update of an existing attempt record.</summary>
    public async Task UpdateAsync(ToolAttempt attempt, CancellationToken ct = default)
    {
        _context.ChangeTracker.Clear();
        var entity = await _context.Attempts.FirstOrDefaultAsync(x => x.Id == attempt.Id, ct)
            ?? throw new InvalidOperationException($"Attempt {attempt.Id} not found.");
        _context.Entry(entity).CurrentValues.SetValues(attempt.ToEntity());
        await _context.SaveChangesAsync(ct);
    }

    /// <summary>Saves what the agent did, in the order in which its log has it.</summary>
    public async Task AddStepsAsync(int attemptId, IReadOnlyList<ToolStep> steps, CancellationToken ct = default)
    {
        _context.AttemptSteps.AddRange(steps.Select((step, index) => step.ToEntity(attemptId, index + 1)));
        await _context.SaveChangesAsync(ct);
    }

    /// <summary>Saves the conditions of the task, each by itself.</summary>
    public async Task AddChecksAsync(int attemptId, IReadOnlyList<AttemptCheck> checks, CancellationToken ct = default)
    {
        _context.AttemptChecks.AddRange(checks.Select(x => x.ToEntity(attemptId)));
        await _context.SaveChangesAsync(ct);
    }

    /// <summary>Saves which tests the attempt added or changed.</summary>
    public async Task AddTestsAsync(ToolAttempt attempt, IReadOnlyCollection<int> memberIds, CancellationToken ct = default)
    {
        var links = await AttemptTestLinks.FindAsync(_context, attempt.CandidateMethodId, memberIds, ct);
        var names = await _context.Members.Where(x => memberIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        _context.AttemptTests.AddRange(memberIds.Select(id => new AttemptTestEntity
        {
            AttemptId = attempt.Id,
            TestName = names[id],
            MemberId = id,
            SourceTestMappingId = links.TryGetValue(id, out var link) ? link : null
        }));
        await _context.SaveChangesAsync(ct);
    }
}
