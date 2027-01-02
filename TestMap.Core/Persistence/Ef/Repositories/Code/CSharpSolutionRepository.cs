using Microsoft.EntityFrameworkCore;
using TestMap.Models.Code;
using TestMap.Persistence.Ef.Mapping.Code;

namespace TestMap.Persistence.Ef.Repositories.Code;

public class CSharpSolutionRepository
{
    private readonly TestMapDbContext _context;

    public CSharpSolutionRepository(TestMapDbContext context)
    {
        _context = context;
    }

    public async Task<int> InsertOrUpdateAsync(CSharpSolutionModel model)
    {
        var existing = await _context.CSharpSolutions.FirstOrDefaultAsync(x => x.FilePath == model.FilePath);

        if (existing != null) return existing.Id;

        var entity = model.ToEntity();
        _context.CSharpSolutions.Add(entity);
        await _context.SaveChangesAsync();
        return entity.Id;
    }
}