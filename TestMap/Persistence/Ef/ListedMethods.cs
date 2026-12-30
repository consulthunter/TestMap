using Microsoft.EntityFrameworkCore;
using TestMap.Models.Experiment;

namespace TestMap.Persistence.Ef;

/// <summary>How a saved list of methods names the methods of this database.</summary>
internal static class ListedMethods
{
    /// <returns>The path and the compiler's id of each of these methods.</returns>
    public static async Task<Dictionary<int, ListedMethod>> LoadAsync(
        TestMapDbContext context, IReadOnlyCollection<int> memberIds, CancellationToken cancellationToken)
    {
        var rows = await (
                from member in context.Members.AsNoTracking()
                join type in context.Objects.AsNoTracking() on member.ObjectEntityId equals type.Id
                join file in context.Files.AsNoTracking() on type.FileId equals file.Id
                where EF.Parameter(memberIds).Contains(member.Id)
                select new { member.Id, member.Signature, file.FilePath })
            .ToListAsync(cancellationToken);

        return rows.ToDictionary(
            x => x.Id,
            x => new ListedMethod { Path = context.Paths.ToSaved(x.FilePath).Replace('\\', '/'), Id = x.Signature });
    }
}
