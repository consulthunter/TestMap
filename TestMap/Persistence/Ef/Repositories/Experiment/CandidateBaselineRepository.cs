using Microsoft.EntityFrameworkCore;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Services.Experiment.Execution;

namespace TestMap.Persistence.Ef.Repositories.Experiment;

public sealed class CandidateBaselineRepository(TestMapDbContext context) : ICandidateBaselineStore
{
    public async Task<CandidateBaselineRecord?> GetAsync(string stableKey, CancellationToken cancellationToken = default)
    {
        var entity = await context.CandidateBaselines
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.StableKey == stableKey, cancellationToken);
        return entity == null
            ? null
            : new CandidateBaselineRecord(
                entity.StableKey,
                entity.ExperimentRunId,
                entity.CandidateMethodId,
                entity.MemberId ?? 0,
                entity.TestRunId,
                entity.Usable,
                entity.FailureReason);
    }

    public async Task SaveAsync(CandidateBaselineRecord record, CancellationToken cancellationToken = default)
    {
        context.CandidateBaselines.Add(new CandidateBaselineEntity
        {
            StableKey = record.StableKey,
            ExperimentRunId = record.ExperimentRunId,
            CandidateMethodId = record.CandidateMethodId,
            MemberId = record.MemberId > 0 ? record.MemberId : null,
            TestRunId = record.TestRunId,
            Usable = record.Usable,
            FailureReason = record.FailureReason,
            CreatedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<string>> GetKeysAsync(string prefix, CancellationToken cancellationToken = default)
    {
        return await context.CandidateBaselines
            .AsNoTracking()
            .Where(x => x.StableKey.StartsWith(prefix))
            .Select(x => x.StableKey)
            .ToListAsync(cancellationToken);
    }
}
