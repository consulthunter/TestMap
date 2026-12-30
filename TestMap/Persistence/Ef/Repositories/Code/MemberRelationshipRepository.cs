using Microsoft.EntityFrameworkCore;
using TestMap.Models.Code;
using TestMap.Persistence.Ef.Mapping.Code;

namespace TestMap.Persistence.Ef.Repositories.Code;

public class MemberRelationshipRepository
{
    private readonly TestMapDbContext _context;

    public MemberRelationshipRepository(TestMapDbContext context)
    {
        _context = context;
    }

    /// <summary>
    /// Saves the relationships that one analysis found and that are new, in one transaction. Those that the same
    /// members already have are loaded with one query.
    /// </summary>
    public async Task SaveAllAsync(IReadOnlyCollection<MemberRelationshipModel> models)
    {
        if (models.Count == 0) return;

        var sourceIds = models.Select(x => x.SourceId).Distinct().ToList();
        var known = (await _context.MemberRelationships
                .AsNoTracking()
                .Where(x => EF.Parameter(sourceIds).Contains(x.SourceId))
                .Select(x => new { x.SourceId, x.TargetId, x.RelationshipType })
                .ToListAsync())
            .Select(x => (x.SourceId, x.TargetId, x.RelationshipType))
            .ToHashSet();
        var added = models
            .Where(x => known.Add((x.SourceId, x.TargetId, x.RelationshipType)))
            .Select(x => x.ToEntity())
            .ToList();
        try
        {
            _context.MemberRelationships.AddRange(added);
            await _context.SaveChangesAsync();
        }
        finally
        {
            foreach (var row in added) _context.Entry(row).State = EntityState.Detached;
        }
    }
}
