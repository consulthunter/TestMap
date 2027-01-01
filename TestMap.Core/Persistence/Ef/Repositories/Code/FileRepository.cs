using Microsoft.EntityFrameworkCore;
using TestMap.Models.Code;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Mapping.Code;

namespace TestMap.Persistence.Ef.Repositories.Code;

public class FileRepository
{
    private readonly TestMapDbContext _context;

    public FileRepository(TestMapDbContext context)
    {
        _context = context;
    }

    /// <summary>The files of the repository, without those that an attempt added.</summary>
    public async Task<List<FileModel>> GetBaselineAsync()
    {
        var entities = await _context.Files.OfOrigin(MemberAnalysisOrigin.Baseline()).ToListAsync();
        return entities.Select(e => e.ToDomain()).ToList();
    }

    /// <summary>An attempt uses the row that the repository has for the file, and adds one only for a new file.</summary>
    public async Task<int> InsertOrUpdateAsync(FileModel model)
    {
        var rows = _context.Files.Where(x => x.FilePath == model.FilePath);
        var existing = await rows.OfOrigin(MemberAnalysisOrigin.Baseline()).FirstOrDefaultAsync()
                       ?? await rows.OfOrigin(new MemberAnalysisOrigin(model.OriginKind, model.OriginAttemptId))
                           .FirstOrDefaultAsync();

        if (existing != null) return existing.Id;

        var entity = model.ToEntity();
        _context.Files.Add(entity);
        await _context.SaveChangesAsync();
        return entity.Id;
    }
}
