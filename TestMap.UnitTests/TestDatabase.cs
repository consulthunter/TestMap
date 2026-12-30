using Microsoft.EntityFrameworkCore;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Experiment;

namespace TestMap.UnitTests;

internal static class TestDatabase
{
    /// <summary>
    /// For tests that aren't about links: a row can name another one that the test doesn't make. The links have their own
    /// tests, in <see cref="Persistence.LayoutLinkTests"/>.
    /// </summary>
    public const string WithoutParents = "Data Source=:memory:;Foreign Keys=False";

    /// <summary>Adds a method that the run looked at and chose.</summary>
    /// <returns>The id in <c>candidate_methods</c>.</returns>
    public static async Task<int> AddCandidateAsync(
        TestMapDbContext db, int experimentRunId, int memberId, string methodName, double complexity = 0)
    {
        var candidate = new CandidateMethodEntity
        {
            ExperimentRunId = experimentRunId,
            CandidateInventory = new CandidateInventoryEntity
            {
                ExperimentRunId = experimentRunId, SourceMemberId = memberId, SourceMethodName = methodName,
                SourceMethodSignature = $"public void {methodName}()", ComplexityScore = complexity
            }
        };
        db.CandidateMethods.Add(candidate);
        await db.SaveChangesAsync();
        return candidate.Id;
    }

    /// <summary>Adds the attempts 1 to 9, without the study that they are of, for tests about what an attempt adds.</summary>
    public static Task AddAttemptsAsync(TestMapDbContext db)
    {
        return db.Database.ExecuteSqlRawAsync("""
            PRAGMA foreign_keys = OFF;
            INSERT INTO attempts (id, kind, candidate_method_id, attempt_number, usage_status, started_at, status,
                                  workspace_integrity_status, coverage_measurement_status, mutation_measurement_status)
            WITH RECURSIVE ids(id) AS (SELECT 1 UNION ALL SELECT id + 1 FROM ids WHERE id < 9)
            SELECT id, 'Agent', 1, 1, '', '2026-01-01', '', '', '', '' FROM ids;
            PRAGMA foreign_keys = ON;
            """);
    }
}
