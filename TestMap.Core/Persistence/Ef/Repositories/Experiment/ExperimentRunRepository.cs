using Microsoft.EntityFrameworkCore;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Mapping.Experiment;

namespace TestMap.Persistence.Ef.Repositories.Experiment;

public class ExperimentRunRepository
{
    private readonly TestMapDbContext _context;

    public ExperimentRunRepository(TestMapDbContext context)
    {
        _context = context;
    }

    public async Task<ExperimentRun?> GetByIdAsync(int id, CancellationToken cancellationToken = default)
    {
        var entity = await _context.ExperimentRuns
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == id, cancellationToken);
        var run = entity?.ToDomain();
        if (run == null) return null;

        // The target is saved once, with the project. A database holds one.
        var project = await _context.Projects.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        run.TargetId = project?.TargetId ?? string.Empty;
        run.RepositoryIdentity = project?.RepositoryIdentity ?? string.Empty;
        run.RequestedCommit = project?.RequestedCommit ?? string.Empty;
        run.ResolvedCommit = project?.ResolvedCommit ?? string.Empty;
        return run;
    }

    /// <summary>
    /// The first run that worked on something under a key with one of these beginnings, or null when none did. That is the
    /// run a resumed one goes on with.
    /// </summary>
    public async Task<ExperimentRun?> GetFirstOfGroupAsync(
        IReadOnlyList<string> stableKeyPrefixes, CancellationToken cancellationToken = default)
    {
        int? first = null;
        foreach (var prefix in stableKeyPrefixes)
        {
            var started = await _context.ExperimentMatrixWorkItems.AsNoTracking()
                .Where(x => x.StableKey.StartsWith(prefix) && x.ExperimentRun != null)
                .MinAsync(x => (int?)x.ExperimentRunId, cancellationToken);
            var measured = await _context.CandidateBaselines.AsNoTracking()
                .Where(x => x.StableKey.StartsWith(prefix))
                .MinAsync(x => (int?)x.ExperimentRunId, cancellationToken);
            foreach (var run in new[] { started, measured })
                if (run < (first ?? int.MaxValue)) first = run;
        }

        return first == null ? null : await GetByIdAsync(first.Value, cancellationToken);
    }

    public async Task<int> InsertAsync(ExperimentRun run, CancellationToken cancellationToken = default)
    {
        var entity = run.ToEntity();
        _context.ExperimentRuns.Add(entity);
        await _context.SaveChangesAsync(cancellationToken);
        return entity.Id;
    }

    public async Task UpdateAsync(ExperimentRun run, CancellationToken cancellationToken = default)
    {
        _context.ChangeTracker.Clear();

        var trackedEntity = await _context.ExperimentRuns
            .FirstOrDefaultAsync(e => e.Id == run.Id, cancellationToken);

        if (trackedEntity == null)
            throw new InvalidOperationException($"Experiment run '{run.Id}' was not found.");

        trackedEntity.StartTime = run.StartedAt;
        trackedEntity.RunUid = run.RunUid;
        trackedEntity.EndTime = run.CompletedAt;
        trackedEntity.Task = run.Task;
        trackedEntity.CandidateSelectionStrategy = run.CandidateSelectionStrategy;
        trackedEntity.Configuration = run.ConfigurationJson;
        trackedEntity.ResultsFilePath = run.ResultsFilePath;
        trackedEntity.CandidateLimit = run.CandidateLimit;
        trackedEntity.Status = string.IsNullOrWhiteSpace(run.Status) ? "Completed" : run.Status;
        trackedEntity.ExperimentSeriesId = run.ExperimentSeriesId;
        trackedEntity.CandidateList = run.CandidateList;
        trackedEntity.CandidateListSha256 = run.CandidateListSha256;
        trackedEntity.TargetManifestSha256 = run.TargetManifestSha256;
        trackedEntity.TargetSourceSha256 = run.TargetSourceSha256;
        trackedEntity.MaterializedAtUtc = run.MaterializedAtUtc;
        trackedEntity.WorkspaceIntegrityStatus = run.WorkspaceIntegrityStatus;
        trackedEntity.ProvenancePolicyVersion = run.ProvenancePolicyVersion;

        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteAsync(int id, CancellationToken cancellationToken = default)
    {
        var entity = await _context.ExperimentRuns.FirstOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (entity != null)
        {
            _context.ExperimentRuns.Remove(entity);
            await _context.SaveChangesAsync(cancellationToken);
        }
    }
}
