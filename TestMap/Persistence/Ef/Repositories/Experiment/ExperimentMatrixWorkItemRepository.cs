using Microsoft.EntityFrameworkCore;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef.Mapping.Experiment;

namespace TestMap.Persistence.Ef.Repositories.Experiment;

public sealed class ExperimentMatrixWorkItemRepository
{
    private readonly TestMapDbContext _context;

    public ExperimentMatrixWorkItemRepository(TestMapDbContext context)
    {
        _context = context;
    }

    public async Task<ExperimentMatrixWorkItem?> GetByStableKeyAsync(
        string stableKey,
        CancellationToken cancellationToken = default)
    {
        var entity = await _context.ExperimentMatrixWorkItems
            .FirstOrDefaultAsync(x => x.StableKey == stableKey, cancellationToken);
        return entity?.ToDomain();
    }

    /// <summary>Whether anything has started under a key with one of these beginnings.</summary>
    public async Task<bool> HasAnyAsync(IReadOnlyList<string> stableKeyPrefixes, CancellationToken cancellationToken = default)
    {
        foreach (var prefix in stableKeyPrefixes)
            if (await _context.ExperimentMatrixWorkItems.AnyAsync(x => x.StableKey.StartsWith(prefix), cancellationToken))
                return true;
        return false;
    }

    /// <returns>The task of an item under one of these keys that isn't this one. Null when all have the same.</returns>
    public async Task<string?> FindOtherObjectiveAsync(
        IReadOnlyList<string> stableKeyPrefixes, string objective, CancellationToken cancellationToken = default)
    {
        foreach (var prefix in stableKeyPrefixes)
            if (await _context.ExperimentMatrixWorkItems.AsNoTracking()
                    .Where(x => x.StableKey.StartsWith(prefix) && x.Objective != objective)
                    .OrderBy(x => x.Id)
                    .Select(x => x.Objective)
                    .FirstOrDefaultAsync(cancellationToken) is { } other)
                return other;
        return null;
    }

    public async Task<int> UpsertAsync(
        ExperimentMatrixWorkItem item,
        CancellationToken cancellationToken = default)
    {
        var existing = await _context.ExperimentMatrixWorkItems
            .FirstOrDefaultAsync(x => x.StableKey == item.StableKey, cancellationToken);

        if (existing == null)
        {
            var entity = item.ToEntity();
            _context.ExperimentMatrixWorkItems.Add(entity);
            await _context.SaveChangesAsync(cancellationToken);
            return entity.Id;
        }

        existing.Status = item.Status;
        existing.StartedAt = item.StartedAt;
        existing.LastHeartbeatAt = item.LastHeartbeatAt;
        existing.CompletedAt = item.CompletedAt;
        existing.ErrorMessage = item.ErrorMessage;
        await _context.SaveChangesAsync(cancellationToken);
        return existing.Id;
    }

    /// <summary>
    /// An item that starts again makes its attempts again, from number 1. Those of the stopped start stay, but no longer
    /// belong to the item.
    /// </summary>
    private async Task UnlinkEarlierAttemptsAsync(int id, CancellationToken cancellationToken)
    {
        await foreach (var attempt in _context.Attempts
                           .Where(x => x.ExperimentMatrixWorkItemId == id).AsAsyncEnumerable()
                           .WithCancellation(cancellationToken))
            attempt.ExperimentMatrixWorkItemId = null;
    }

    /// <summary>Marks an item as running, with the settings that its attempts run with this time.</summary>
    public async Task StartAsync(
        int id, string? effectiveProfileJson, CancellationToken cancellationToken = default)
    {
        var entity = await _context.ExperimentMatrixWorkItems.FirstAsync(x => x.Id == id, cancellationToken);
        entity.EffectiveProfileJson = effectiveProfileJson;
        await UpdateStatusAsync(id, ExperimentMatrixWorkItemStatus.Running, cancellationToken: cancellationToken);
    }

    public async Task UpdateStatusAsync(
        int id,
        string status,
        string? errorMessage = null,
        CancellationToken cancellationToken = default)
    {
        var entity = await _context.ExperimentMatrixWorkItems.FirstAsync(x => x.Id == id, cancellationToken);
        if (status is ExperimentMatrixWorkItemStatus.Running or ExperimentMatrixWorkItemStatus.Skipped)
            await UnlinkEarlierAttemptsAsync(id, cancellationToken);
        entity.Status = status;
        entity.LastHeartbeatAt = DateTime.UtcNow;

        if (status == ExperimentMatrixWorkItemStatus.Running)
            entity.StartedAt ??= DateTime.UtcNow;

        if (status is ExperimentMatrixWorkItemStatus.Completed or ExperimentMatrixWorkItemStatus.Failed or ExperimentMatrixWorkItemStatus.Skipped)
            entity.CompletedAt = DateTime.UtcNow;

        if (!string.IsNullOrWhiteSpace(errorMessage))
            entity.ErrorMessage = errorMessage;

        await _context.SaveChangesAsync(cancellationToken);
    }
}
