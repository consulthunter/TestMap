using Microsoft.EntityFrameworkCore;
using TestMap.Models.Results;
using TestMap.Persistence.Ef.Mappings;

namespace TestMap.Persistence.Ef.Repositories.Testing;

public class TestResultRepository
{
    private readonly TestMapDbContext _context;

    public TestResultRepository(TestMapDbContext context)
    {
        _context = context;
    }

    public async Task InsertAsync(IEnumerable<TestResultModel> models, int testRunId)
    {
        var entities = models.Select(x => x.ToEntity(testRunId));
        await _context.TestResults.AddRangeAsync(entities);
        await _context.SaveChangesAsync();
    }
}
