using Microsoft.EntityFrameworkCore;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef;

namespace TestMap.Services.TestGeneration.TargetSelection;

/// <summary>A mutant of a method, with what the repository's own tests did to it.</summary>
public sealed record BaselineMutant(int MutantId, string Status)
{
    /// <returns>For each method, its mutants in the newest baseline that has any for it.</returns>
    public static async Task<Dictionary<int, List<BaselineMutant>>> LoadByMethodAsync(
        TestMapDbContext dbContext, CancellationToken cancellationToken)
    {
        var rows = await (
                from result in dbContext.MutantResults.AsNoTracking()
                join mutant in dbContext.Mutants.AsNoTracking() on result.MutantId equals mutant.Id
                join report in dbContext.MutationTestingReports.AsNoTracking()
                    on result.MutationTestingReportId equals report.Id
                where mutant.MemberId != null && report.ReportRole == TestReportRole.RepositoryBaseline
                select new
                {
                    MemberId = mutant.MemberId!.Value, MutantId = mutant.Id, ReportId = report.Id, report.TestRunId,
                    result.Status
                })
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(x => x.MemberId)
            .ToDictionary(
                x => x.Key,
                x =>
                {
                    // One baseline can write several reports, for example one for each solution.
                    var newest = x.MaxBy(row => row.ReportId)!;
                    return x
                        .Where(row => row.ReportId == newest.ReportId ||
                                      (row.TestRunId != null && row.TestRunId == newest.TestRunId))
                        .Select(row => new BaselineMutant(row.MutantId, row.Status))
                        .ToList();
                });
    }
}
