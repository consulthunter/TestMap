using Microsoft.EntityFrameworkCore;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef.Mapping.Experiment;

namespace TestMap.Persistence.Ef.Repositories.Experiment;

public class CandidateInventoryRepository
{
    private readonly TestMapDbContext _context;

    public CandidateInventoryRepository(TestMapDbContext context)
    {
        _context = context;
    }

    /// <summary>
    /// Saves what one selection looked at. The selection of an experiment stays as it is. One that belongs to no
    /// experiment only describes the database as it is now, so the next one like it takes its place.
    /// </summary>
    public async Task<IReadOnlyList<CandidateInventoryItem>> SaveSelectionAsync(
        int? experimentRunId,
        IReadOnlyCollection<CandidateInventoryItem> items,
        CancellationToken cancellationToken = default)
    {
        if (experimentRunId == null)
            _context.CandidateInventory.RemoveRange(
                await _context.CandidateInventory
                    .Where(x => x.ExperimentRunId == null)
                    .ToListAsync(cancellationToken));

        foreach (var item in items) item.ExperimentRunId = experimentRunId;
        var entities = items.Select(x => x.ToEntity()).ToList();
        _context.CandidateInventory.AddRange(entities);
        await _context.SaveChangesAsync(cancellationToken);

        return entities.Select(x => x.ToDomain()).ToList();
    }

    /// <summary>Counts what the task could work on. A method that was only looked at, and has no gap, isn't one of these.</summary>
    /// <param name="experimentRunId">Null counts the selection that belongs to no experiment.</param>
    public Task<int> CountAsync(int? experimentRunId, CancellationToken cancellationToken = default)
    {
        return _context.CandidateInventory
            .CountAsync(
                x => x.ExperimentRunId == experimentRunId && (x.GapGroup != null || x.GapReason == string.Empty),
                cancellationToken);
    }

    /// <param name="experimentRunId">Null counts the selection that belongs to no experiment.</param>
    public Task<int> CountEligibleAsync(int? experimentRunId, CancellationToken cancellationToken = default)
    {
        return _context.CandidateInventory
            .CountAsync(x => x.ExperimentRunId == experimentRunId && x.IsExperimentEligible, cancellationToken);
    }
}
