using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Repositories.Testing;
using TestMap.Rules;

namespace TestMap.Services.TestExecution.Collection;

/// <summary>Remembers in the database what the last baseline of a repository was collected with, and finds it again.</summary>
public sealed class CollectedResultsStore(TestMapDbContext database, EnvironmentRecordRepository records)
{
    /// <summary>The layout of the databases that this build makes: the id of its last migration.</summary>
    public static string Layout { get; } = typeof(TestMapDbContext).Assembly.GetTypes()
        .Select(x => x.GetCustomAttribute<MigrationAttribute>()?.Id).OfType<string>().Max(StringComparer.Ordinal)!;

    /// <summary>
    /// Written last, when every result of the run is in the database. The next baseline takes it away before it starts,
    /// so an interrupted one leaves none.
    /// </summary>
    public Task SaveAsync(string runId, string key, CancellationToken cancellationToken = default)
    {
        return records.AddAsync(
            [
                Answer(CollectionRules.CollectionId, runId, "The run that the baseline results come from. All of them are saved."),
                Answer(CollectionRules.KeyId, key, "What it was collected with, besides the answers in the other rows.")
            ],
            cancellationToken);
    }

    /// <summary>Says that the code was analyzed completely, or what is missing.</summary>
    public Task SaveAnalysisAsync(IReadOnlyCollection<string> problems, CancellationToken cancellationToken = default)
    {
        return records.AddAsync(
            [
                Answer(
                    CollectionRules.AnalysisId,
                    problems.Count == 0 ? CollectionRules.Complete : string.Join(" ", problems),
                    "Whether all code of the repository was analyzed.")
            ],
            cancellationToken);
    }

    /// <returns>The last baseline, or null when none was saved completely.</returns>
    public async Task<CollectedResults?> FindAsync(CancellationToken cancellationToken = default)
    {
        var stored = await records.GetAsync(cancellationToken);
        if (!stored.TryGetValue(CollectionRules.CollectionId, out var run) ||
            !stored.TryGetValue(CollectionRules.KeyId, out var key)) return null;

        // Without the row, the run ended before the analysis was looked at.
        var analysis = stored.GetValueOrDefault(CollectionRules.AnalysisId)?.Value ?? "It isn't known whether all code was analyzed.";
        return new CollectedResults(
            run.Value,
            key.Value,
            stored.ToDictionary(x => x.Key, x => x.Value.Value),
            await FindProblemAsync(run.Value, cancellationToken),
            analysis == CollectionRules.Complete ? string.Empty : analysis);
    }

    private static EnvironmentAnswer Answer(string question, string value, string reason)
    {
        return new EnvironmentAnswer(question, value, EnvironmentSources.Default, string.Empty, null, reason);
    }

    /// <summary>Looks at the results themselves, because rows can be deleted by hand or by another program.</summary>
    private async Task<string> FindProblemAsync(string runId, CancellationToken cancellationToken)
    {
        var latest = await database.TestRuns.AsNoTracking()
            .Where(x => x.ReportRole == TestReportRole.RepositoryBaseline)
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
