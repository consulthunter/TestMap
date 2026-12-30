using Microsoft.EntityFrameworkCore;
using TestMap.Models.Code;
using TestMap.Persistence.Ef.Mapping.Code;

namespace TestMap.Persistence.Ef.Repositories.Code;

public class FileRepository
{
    private readonly TestMapDbContext _context;

    public FileRepository(TestMapDbContext context)
    {
        _context = context;
    }

    public async Task<List<FileModel>> GetAllAsync()
    {
        var entities = await _context.Files.ToListAsync();
        return entities.Select(e => e.ToDomain()).ToList();
    }

    public async Task<int> InsertOrUpdateAsync(FileModel model)
    {
        var existing = await _context.Files.FirstOrDefaultAsync(x => x.FilePath == model.FilePath);

        if (existing != null) return existing.Id;

        var entity = model.ToEntity();
        _context.Files.Add(entity);
        await _context.SaveChangesAsync();
        return entity.Id;
    }
}
