using Microsoft.EntityFrameworkCore;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Mapping.Experiment;

namespace TestMap.Persistence.Ef.Repositories.Experiment;

public class CandidateMethodRepository
{
    private readonly TestMapDbContext _context;

    public CandidateMethodRepository(TestMapDbContext context)
    {
        _context = context;
    }

    /// <summary>
    /// Loads the candidates chosen by the first run of a resume group, in the order that run
    /// worked through them, or an empty list when no run in the group has started any work.
    /// </summary>
    /// <remarks>
    /// The group is found through its work-item keys rather than experiment_runs, because a group
    /// can be named by a series id, a run id, or a free-form ResumeRunId, and only the keys record
    /// which one applied. The first run is authoritative: later runs either copied its candidates
    /// or selected their own by mistake.
    /// </remarks>
    public async Task<List<CandidateMethod>> GetForResumeGroupAsync(
        IReadOnlyList<string> stableKeyPrefixes,
        CancellationToken cancellationToken = default)
    {
        int? firstRunId = null;
        foreach (var prefix in stableKeyPrefixes)
        {
            var runId = await _context.ExperimentMatrixWorkItems
                .AsNoTracking()
                .Where(x => x.StableKey.StartsWith(prefix) &&
                            x.ExperimentRun != null)
                .MinAsync(x => (int?)x.ExperimentRunId, cancellationToken);
            if (runId.HasValue && (!firstRunId.HasValue || runId < firstRunId)) firstRunId = runId;
        }

        if (!firstRunId.HasValue) return [];

        var entities = await _context.CandidateMethods
            .AsNoTracking()
            .Where(x => x.ExperimentRunId == firstRunId.Value)
            .Include(x => x.CandidateInventory!.TargetTests)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);
        return entities.Select(x => x.ToDomain()).ToList();
    }

    public async Task<int> InsertAsync(CandidateMethod candidateMethod, CancellationToken cancellationToken = default)
    {
        var entity = candidateMethod.ToEntity();
        _context.CandidateMethods.Add(entity);
        await _context.SaveChangesAsync(cancellationToken);
        return entity.Id;
    }
}
