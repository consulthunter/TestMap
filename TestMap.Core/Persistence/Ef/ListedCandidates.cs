using Microsoft.EntityFrameworkCore;
using TestMap.Models.Experiment;

namespace TestMap.Persistence.Ef;

/// <summary>How a saved list names what is in this database.</summary>
internal static class ListedCandidates
{
    /// <returns>
    /// The name of each candidate, in the same order: the path and the compiler's id of a method or test, and what a
    /// group or bug is called. The id is empty when the compiler gave none.
    /// </returns>
    public static async Task<IReadOnlyList<ListedCandidate>> LoadAsync(
        TestMapDbContext context, IReadOnlyCollection<CandidateMethod> candidates, CancellationToken cancellationToken)
    {
        var memberIds = candidates.Select(x => x.SubjectMemberId).OfType<int>().Distinct().ToList();
        var rows = await (
                from member in context.Members.AsNoTracking()
                join type in context.Objects.AsNoTracking() on member.ObjectEntityId equals type.Id
                join file in context.Files.AsNoTracking() on type.FileId equals file.Id
                where EF.Parameter(memberIds).Contains(member.Id)
                select new { member.Id, member.Signature, file.FilePath })
            .ToListAsync(cancellationToken);

        var byId = rows.ToDictionary(
            x => x.Id,
            x => new ListedCandidate { Path = context.Paths.ToSaved(x.FilePath).Replace('\\', '/'), Id = x.Signature });
        return candidates
            .Select(x => x.SubjectMemberId is { } id
                ? byId.GetValueOrDefault(id) ?? new ListedCandidate()
                : new ListedCandidate { Id = x.SubjectName ?? string.Empty })
            .ToList();
    }
}
