using Microsoft.EntityFrameworkCore;

namespace TestMap.Persistence.Ef.Repositories.Experiment;

internal static class AttemptTestLinks
{
    /// <summary>How each of these tests reaches the method that the attempt is about. A test that doesn't isn't in the list.</summary>
    public static async Task<IReadOnlyDictionary<int, int>> FindAsync(
        TestMapDbContext context, int candidateMethodId, IReadOnlyCollection<int> testMemberIds,
        CancellationToken cancellationToken)
    {
        return await (
            from link in context.SourceTestMappings.AsNoTracking()
            join selected in context.CandidateInventory on (int?)link.SourceMemberId equals selected.SourceMemberId
            join candidate in context.CandidateMethods on selected.Id equals candidate.CandidateInventoryId
            where candidate.Id == candidateMethodId && testMemberIds.Contains(link.TestMemberId)
            select new { link.TestMemberId, link.Id }
        ).ToDictionaryAsync(x => x.TestMemberId, x => x.Id, cancellationToken);
    }
}
