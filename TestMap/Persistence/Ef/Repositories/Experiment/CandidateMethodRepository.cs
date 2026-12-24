using Microsoft.EntityFrameworkCore;
using TestMap.Models.Experiment;
using TestMap.Models.Testing;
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

    public async Task<CandidateMethod?> GetByIdAsync(int id, CancellationToken cancellationToken = default)
    {
        var entity = await _context.CandidateMethods
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        return entity?.ToDomain();
    }

    public async Task<List<CandidateMethod>> GetByExperimentRunIdAsync(int experimentRunId,
        CancellationToken cancellationToken = default)
    {
        var entities = await _context.CandidateMethods
            .AsNoTracking()
            .Where(c => c.ExperimentRunId == experimentRunId)
            .OrderBy(c => c.SourceMethodName)
            .ToListAsync(cancellationToken);

        return entities.Select(x => x.ToDomain()).ToList();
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
        int projectId,
        IReadOnlyList<string> stableKeyPrefixes,
        CancellationToken cancellationToken = default)
    {
        int? firstRunId = null;
        foreach (var prefix in stableKeyPrefixes)
        {
            var runId = await _context.ExperimentMatrixWorkItems
                .AsNoTracking()
                .Where(x => x.StableKey.StartsWith(prefix) &&
                            x.ExperimentRun != null &&
                            x.ExperimentRun.ProjectId == projectId)
                .MinAsync(x => (int?)x.ExperimentRunId, cancellationToken);
            if (runId.HasValue && (!firstRunId.HasValue || runId < firstRunId)) firstRunId = runId;
        }

        if (!firstRunId.HasValue) return [];

        var entities = await _context.CandidateMethods
            .AsNoTracking()
            .Where(x => x.ExperimentRunId == firstRunId.Value)
            .OrderBy(x => x.Id)
            .ToListAsync(cancellationToken);
        var candidates = entities.Select(x => x.ToDomain()).ToList();

        // Complexity is reported per attempt but not stored on the candidate row. Selection reads
        // it from the repository baseline, so restore it from the earliest one.
        foreach (var candidate in candidates)
            candidate.ComplexityScore = await (
                    from coverage in _context.MemberCoverages.AsNoTracking()
                    join report in _context.CoverageReports.AsNoTracking() on coverage.CoverageReportId equals report.Id
                    where coverage.MemberId == candidate.MemberId
                          && coverage.AttributionStatus == "Mapped"
                          && report.ReportRole == TestReportRole.RepositoryBaseline
                          && report.HasUsableCoverage
                    orderby report.Id, coverage.Id
                    select (double?)coverage.Complexity)
                .FirstOrDefaultAsync(cancellationToken) ?? 0.0;

        return candidates;
    }

    public Task<List<CandidateMethod>> GetByExperimentAsync(int experimentRunId,
        CancellationToken cancellationToken = default)
    {
        return GetByExperimentRunIdAsync(experimentRunId, cancellationToken);
    }

    public async Task<List<CandidateMethod>> GetUnprocessedAsync(int experimentRunId,
        CancellationToken cancellationToken = default)
    {
        var entities = await _context.CandidateMethods
            .AsNoTracking()
            .Where(c => c.ExperimentRunId == experimentRunId)
            .Where(c => !c.GenerationAttempts.Any())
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

    public async Task BulkInsertAsync(List<CandidateMethod> candidateMethods,
        CancellationToken cancellationToken = default)
    {
        var entities = candidateMethods.Select(x => x.ToEntity()).ToList();
        _context.CandidateMethods.AddRange(entities);
        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateAsync(CandidateMethod candidateMethod, CancellationToken cancellationToken = default)
    {
        _context.ChangeTracker.Clear();

        var entity = await _context.CandidateMethods
            .FirstOrDefaultAsync(c => c.Id == candidateMethod.Id, cancellationToken);

        if (entity == null)
            throw new InvalidOperationException($"Candidate method '{candidateMethod.Id}' was not found.");

        _context.Entry(entity).CurrentValues.SetValues(candidateMethod.ToEntity());
        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteAsync(int id, CancellationToken cancellationToken = default)
    {
        var entity = await _context.CandidateMethods.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (entity != null)
        {
            _context.CandidateMethods.Remove(entity);
            await _context.SaveChangesAsync(cancellationToken);
        }
    }
}
