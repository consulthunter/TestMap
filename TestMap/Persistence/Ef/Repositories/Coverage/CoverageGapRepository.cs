using Microsoft.EntityFrameworkCore;
using TestMap.Models.Coverage;
using TestMap.Persistence.Ef.Mappings;

namespace TestMap.Persistence.Ef.Repositories.Coverage;

public class CoverageGapRepository
{
    private readonly TestMapDbContext _context;

    public CoverageGapRepository(TestMapDbContext context)
    {
        _context = context;
    }

    public async Task ReplaceForMemberAsync(
        int memberId,
        int coverageReportId,
        IReadOnlyCollection<CoverageGapModel> gaps)
    {
        var existing = await _context.CoverageGaps
            .Where(x => x.MemberId == memberId && x.CoverageReportId == coverageReportId)
            .ToListAsync();

        if (existing.Count > 0) _context.CoverageGaps.RemoveRange(existing);

        if (gaps.Count > 0) _context.CoverageGaps.AddRange(gaps.Select(x => x.ToEntity()));

        await _context.SaveChangesAsync();
    }
}