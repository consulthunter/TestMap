using Microsoft.EntityFrameworkCore;
using TestMap.Models.Code;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef;
using TestMap.Services.StaticAnalysis;
using TestMap.Services.TestExecution.Images;

namespace TestMap.Experiments.RedundantTests;

/// <param name="AttemptId">The attempt that wrote the test. Null for a test of the repository.</param>
/// <param name="FilePath">The file of the test.</param>
public sealed record FoundRedundancy(int? AttemptId, string FilePath, TestRedundancy Result);

/// <summary>Asks <see cref="RedundantTestRule"/> about the tests of one repository, with what is saved about them.</summary>
public sealed class RedundantTestSearch(TestMapDbContext database, KnownFlakyTests flaky)
{
    private const string NoReport = "There is no report that says which tests killed each mutant.";

    /// <returns>Every test of the repository, judged by its newest baseline. Empty without one.</returns>
    public async Task<IReadOnlyList<FoundRedundancy>> FindInRepositoryAsync(CancellationToken cancellationToken = default)
    {
        var baseline = await database.TestRuns.AsNoTracking()
            .Where(x => x.ReportRole == TestReportRole.RepositoryBaseline)
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .Select(x => (int?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (baseline is not { } runId) return [];

        var tests = await LoadTestsAsync(runId, cancellationToken);
        var mutants = await LoadMutantsAsync(runId, cancellationToken);
        var toJudge = tests.Values
            .Select(x => mutants == null ? x.Test with { NotJudged = x.Test.NotJudged ?? NoReport } : x.Test)
            .ToList();
        return RedundantTestRule.Judge(toJudge, mutants ?? [])
            .Select(x => new FoundRedundancy(null, tests[x.Test.Id].FilePath, x))
            .ToList();
    }

    /// <returns>
    /// Every test that an attempt added, judged beside the tests of the repository. Those of an attempt that got no mutation
    /// report aren't judged.
    /// </returns>
    public async Task<IReadOnlyList<FoundRedundancy>> FindInAttemptsAsync(CancellationToken cancellationToken = default)
    {
        var added = (await (
                    from link in database.AttemptTests.AsNoTracking()
                    join attempt in database.Attempts.AsNoTracking() on link.AttemptId equals attempt.Id
                    where link.MemberId != null
                    orderby attempt.Id, link.MemberId
                    select new { attempt.Id, attempt.TestRunId, MemberId = link.MemberId!.Value })
                .ToListAsync(cancellationToken))
            .GroupBy(x => x.Id);

        var found = new List<FoundRedundancy>();
        foreach (var attempt in added)
        {
            var runId = attempt.First().TestRunId;
            var own = attempt.Select(x => x.MemberId).ToHashSet();
            var tests = await LoadTestsAsync(runId, cancellationToken, own);
            var mutants = runId == null ? null : await LoadMutantsAsync(runId.Value, cancellationToken);

            // A test of the attempt is asked about, and can't take the place of another one.
            var toJudge = tests.Values
                .Select(x => own.Contains(x.Test.Id)
                    ? x.Test with { CanReplace = false, NotJudged = x.Test.NotJudged ?? (mutants == null ? NoReport : null) }
                    : x.Test with { NotJudged = x.Test.NotJudged ?? string.Empty })
                .ToList();
            found.AddRange(RedundantTestRule.Judge(toJudge, mutants ?? [])
                .Where(x => own.Contains(x.Test.Id))
                .Select(x => new FoundRedundancy(attempt.Key, tests[x.Test.Id].FilePath, x)));
        }

        return found;
    }

    private sealed record FoundTest(TestToJudge Test, string FilePath);

    /// <summary>The repository's tests and those of an attempt, with what keeps one from being judged.</summary>
    private async Task<Dictionary<int, FoundTest>> LoadTestsAsync(
        int? runId, CancellationToken cancellationToken, IReadOnlySet<int>? ofTheAttempt = null)
    {
        var own = ofTheAttempt ?? new HashSet<int>();
        var rows = await (
                from test in database.Members.AsNoTracking()
                join type in database.Objects.AsNoTracking() on test.ObjectEntityId equals type.Id
                join file in database.Files.AsNoTracking() on type.FileId equals file.Id
                where test.IsTestMember && test.Kind == "method" &&
                      (test.OriginKind == MemberOrigin.Baseline || EF.Parameter(own).Contains(test.Id))
                select new { test.Id, test.Name, type.Signature, type.Namespace, TypeName = type.Name, file.FilePath })
            .ToListAsync(cancellationToken);
        var outcomes = (await database.TestResults.AsNoTracking()
                .Where(x => x.TestRunId == runId && x.MethodId != null)
                .Select(x => new { MethodId = x.MethodId!.Value, x.Outcome })
                .ToListAsync(cancellationToken))
            .ToLookup(x => x.MethodId, x => x.Outcome);

        return rows.ToDictionary(x => x.Id, x =>
        {
            var type = TypeId.FullName(x.Signature, x.Namespace, x.TypeName);
            var notJudged = flaky.Contains(type, x.Name)
                ? "It is flaky: it passed in one check run of the image and failed in another."
                : DescribeOutcome(outcomes[x.Id].ToList());
            return new FoundTest(new TestToJudge(x.Id, $"{type}.{x.Name}", notJudged, notJudged == null), x.FilePath);
        });
    }

    private static string? DescribeOutcome(IReadOnlyList<string> outcomes)
    {
        if (outcomes.Count == 0) return "It isn't in the results of the test run.";

        // One case that didn't run or didn't pass is enough: Stryker leaves it out, and the others don't speak for it.
        var other = outcomes.FirstOrDefault(x => !x.Equals("Passed", StringComparison.OrdinalIgnoreCase));
        return other == null ? null : $"Its outcome in the test run was '{other}'.";
    }

    /// <returns>Null when the run has no report with whole lists.</returns>
    private async Task<List<MutantTests>?> LoadMutantsAsync(int runId, CancellationToken cancellationToken)
    {
        var reports = await database.MutationTestingReports.AsNoTracking()
            .Where(x => x.TestRunId == runId)
            .Select(x => new { x.Id, x.RanAllTests })
            .ToListAsync(cancellationToken);
        if (reports.Count == 0 || reports.Any(x => !x.RanAllTests)) return null;

        var ids = reports.Select(x => x.Id).ToList();
        var results = await database.MutantResults.AsNoTracking()
            .Where(x => EF.Parameter(ids).Contains(x.MutationTestingReportId))
            .OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.Status, x.IsStatic, x.OtherTestsReached, x.OtherTestsKilled })
            .ToListAsync(cancellationToken);
        var tests = (await (
                    from link in database.MutantTests.AsNoTracking()
                    join result in database.MutantResults.AsNoTracking() on link.MutantResultId equals result.Id
                    where EF.Parameter(ids).Contains(result.MutationTestingReportId)
                    select new { link.MutantResultId, link.TestMemberId, link.Killed })
                .ToListAsync(cancellationToken))
            .ToLookup(x => x.MutantResultId);

        var mutants = new List<MutantTests>(results.Count);
        foreach (var result in results)
        {
            var isKilled = result.Status is "Killed";
            var isTimeout = result.Status is "Timeout";
            var wasTested = isKilled || isTimeout || result.Status is "Survived";
            var reached = tests[result.Id].Select(x => x.TestMemberId).ToList();
            var killed = tests[result.Id].Where(x => x.Killed).Select(x => x.TestMemberId).ToList();

            // Any test could be the one that is missing, so none can be judged.
            if (wasTested && !result.IsStatic && result.OtherTestsReached == null) return null;

            mutants.Add(new MutantTests(
                reached, killed, wasTested, result.IsStatic,
                result.OtherTestsReached > 0 ? "It runs a mutant that a test also runs which wasn't found in the code." : null,
                isTimeout ? "It runs a mutant that made the tests run too long, and Stryker doesn't say which test did that."
                : result.OtherTestsKilled > 0 ? "It runs a mutant that a test also kills which wasn't found in the code."
                : isKilled && killed.Count == 0 ? "It runs a mutant that was killed, and Stryker doesn't say by which test."
                : null));
        }

        return mutants;
    }
}
