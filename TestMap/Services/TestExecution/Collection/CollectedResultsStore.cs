using Microsoft.EntityFrameworkCore;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Repositories.Testing;
using TestMap.Rules;

namespace TestMap.Services.TestExecution.Collection;

/// <summary>Remembers what the last baseline of a repository was measured with, and finds it again.</summary>
public sealed class CollectedResultsStore(TestMapDbContext database, EnvironmentRecordRepository records)
{
    /// <summary>This build of the program. Every change of the code gives another one.</summary>
    public static string Build { get; } = typeof(CollectedResultsStore).Module.ModuleVersionId.ToString("N");

    /// <summary>
    /// Written last, when every result of the run is in the database. The next baseline takes it away before it starts,
    /// so an interrupted one leaves none.
    /// </summary>
    public Task SaveAsync(int projectId, string runId, string key, CancellationToken cancellationToken = default)
    {
        return records.AddAsync(
            projectId,
            [
                new EnvironmentAnswer(
                    CollectionRules.CollectionId, runId, EnvironmentSources.Default, string.Empty, null,
                    "The run that the baseline results come from. All of them are saved."),
                new EnvironmentAnswer(
                    CollectionRules.KeyId, key, EnvironmentSources.Default, string.Empty, null,
                    "What that run was measured with, besides the answers in the other rows.")
            ],
            cancellationToken);
    }

    /// <returns>The last baseline, or null when none was saved completely.</returns>
    public async Task<CollectedResults?> FindAsync(int projectId, CancellationToken cancellationToken = default)
    {
        var stored = await records.GetAsync(projectId, cancellationToken);
        if (!stored.TryGetValue(CollectionRules.CollectionId, out var run) ||
            !stored.TryGetValue(CollectionRules.KeyId, out var key)) return null;

        return new CollectedResults(
            run.Value,
            key.Value,
            stored.ToDictionary(x => x.Key, x => x.Value.Value),
            await FindProblemAsync(projectId, run.Value, cancellationToken));
    }

    /// <summary>Looks at the results themselves, because rows can be deleted by hand or by another program.</summary>
    private async Task<string> FindProblemAsync(int projectId, string runId, CancellationToken cancellationToken)
    {
        var latest = await database.TestRuns.AsNoTracking()
            .Where(x => x.ProjectId == projectId && x.ReportRole == TestReportRole.RepositoryBaseline)
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (latest?.RunId != runId) return "Another baseline came after it.";
        if (latest.FailureAnalysis != null) return "It failed.";
        if (!await database.TestResults.AsNoTracking().AnyAsync(x => x.TestRunId == latest.Id, cancellationToken))
            return "Its test results aren't there.";
        if (!await database.CoverageReports.AsNoTracking().AnyAsync(
                x => x.TestRunId == latest.Id && x.HasUsableCoverage, cancellationToken))
            return "Its coverage isn't there.";
        return await database.MutationTestingReports.AsNoTracking().AnyAsync(
            x => x.TestRunId == latest.Id && x.ReportRole == TestReportRole.RepositoryBaseline, cancellationToken)
            ? string.Empty
            : "Its mutation report isn't there.";
    }
}
