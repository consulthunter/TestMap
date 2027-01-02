using Microsoft.EntityFrameworkCore;
using TestMap.Models.Code;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Mapping.Code;

namespace TestMap.Persistence.Ef.Repositories.Code;

public class ObjectRepository
{
    private readonly TestMapDbContext _context;

    public ObjectRepository(TestMapDbContext context)
    {
        _context = context;
    }

    /// <summary>The types of the repository, without those that an attempt added.</summary>
    public async Task<List<ObjectModel>> GetBaselineAsync()
    {
        var entities = await _context.Objects.OfOrigin(MemberAnalysisOrigin.Baseline()).ToListAsync();
        return entities.Select(x => x.ToDomain()).ToList();
    }

    /// <summary>A type has one row for each file that declares it. The name alone doesn't tell <c>Result</c> from <c>Result&lt;T&gt;</c>.</summary>
    /// <remarks>
    /// An attempt that adds a method to a type of the repository leaves the type's row and its text as they are. The
    /// attempt itself keeps the file that it changed.
    /// </remarks>
    public async Task<int> InsertOrUpdateAsync(ObjectModel model)
    {
        var rows = _context.Objects.Where(x => x.FileId == model.FileId && x.Signature == model.Signature);
        var existing = await rows.OfOrigin(MemberAnalysisOrigin.Baseline()).FirstOrDefaultAsync();
        if (model.OriginKind != MemberOrigin.Baseline)
        {
            if (existing != null) return existing.Id;
            existing = await rows.OfOrigin(new MemberAnalysisOrigin(model.OriginKind, model.OriginAttemptId))
                .FirstOrDefaultAsync();
        }

        if (existing != null)
        {
            if (HasChanged(existing, model))
            {
                existing.Namespace = model.Namespace;
                existing.Name = model.Name;
                existing.Kind = model.Kind;
                existing.Attributes = model.Attributes;
                existing.Modifiers = model.Modifiers;
                existing.FullString = model.FullString;
                existing.IsTestObject = model.IsTestObject;
                existing.TestFramework = model.TestFramework;
                existing.Location = model.Location;
                await _context.SaveChangesAsync();
            }

            return existing.Id;
        }

        var entity = model.ToEntity();
        _context.Objects.Add(entity);
        await _context.SaveChangesAsync();
        return entity.Id;
    }

    private static bool HasChanged(Entities.Code.ObjectEntity entity, ObjectModel model)
    {
        return entity.Namespace != model.Namespace ||
               entity.Name != model.Name ||
               entity.Kind != model.Kind ||
               !entity.Attributes.SequenceEqual(model.Attributes) ||
               !entity.Modifiers.SequenceEqual(model.Modifiers) ||
               entity.FullString != model.FullString ||
               entity.IsTestObject != model.IsTestObject ||
               entity.TestFramework != model.TestFramework ||
               entity.Location.StartLineNumber != model.Location.StartLineNumber ||
               entity.Location.BodyStartPosition != model.Location.BodyStartPosition ||
               entity.Location.EndLineNumber != model.Location.EndLineNumber ||
               entity.Location.BodyEndPosition != model.Location.BodyEndPosition;
    }
}