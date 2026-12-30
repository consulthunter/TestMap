using Microsoft.EntityFrameworkCore;
using TestMap.App;
using TestMap.Models.Code;
using TestMap.Models.MutationTesting;
using TestMap.Models.Results;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Repositories.MutationTesting;

namespace TestMap.Services.TestExecution.Mapping;

/// <summary>
/// Compares the links from tests to methods with the tests that Stryker lists for each mutant. A test that never ran a
/// method can't test it. The result says how good the tracing is, and helps to choose between equal examples. It
/// removes no link.
/// </summary>
public class TestLinkCheckService(ProjectContext context, TestMapDbContext dbContext)
{
    /// <summary>For these, Stryker knows which tests ran the mutant. The others weren't tested at all.</summary>
    private static readonly HashSet<string> TestedStatuses =
        new(StringComparer.OrdinalIgnoreCase) { "Killed", "Survived", "Timeout", "NoCoverage" };

    /// <param name="reports">
    /// The reports of the baseline of the whole repository. One of them is enough to say that a test ran a method.
    /// </param>
    public async Task SaveAsync(
        IReadOnlyCollection<StrykerMutationResults> reports, CancellationToken cancellationToken = default)
    {
        var links = await dbContext.SourceTestMappings.ToListAsync(cancellationToken);
        if (links.Count == 0 || reports.Count == 0) return;

        var testIds = links.Select(x => x.TestMemberId).ToHashSet();
        var sourceIds = links.Select(x => x.SourceMemberId).ToHashSet();
        var members = (await (
                from member in dbContext.Members.AsNoTracking()
                join type in dbContext.Objects.AsNoTracking() on member.ObjectEntityId equals type.Id
                join file in dbContext.Files.AsNoTracking() on type.FileId equals file.Id
                where member.OriginKind == MemberOrigin.Baseline
                select new { member.Id, member.IsTestMember, member.Location, file.FilePath })
            .ToListAsync(cancellationToken))
            .Select(x => new Place(x.Id, x.IsTestMember, x.FilePath, x.Location))
            .ToList();
        var tests = members.Where(x => testIds.Contains(x.MemberId)).ToList();
        // All members with code count, so that a mutant in an inner function isn't given to the one around it.
        var sources = members.Where(x => !x.IsTest).ToList();

        var seen = reports.Select(x => Read(x, tests, sources, sourceIds)).ToList();
        foreach (var link in links)
        {
            var results = seen
                .Select(x => x.Compare(link.SourceMemberId, link.TestMemberId))
                .Where(x => x != null)
                .ToList();
            // A link that no report says something about keeps what an earlier baseline said.
            if (results.Count == 0) continue;

            link.MutantsReached = results.Max();
            link.StrykerAgrees = link.MutantsReached > 0;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        foreach (var kind in links.GroupBy(x => x.LinkKind).OrderBy(x => x.Key))
            context.Project.Logger?.Information(
                "Links of kind {Kind} compared with the tests that ran the mutants: {Agree} agree, {Disagree} don't, {Unknown} unknown.",
                kind.Key,
                kind.Count(x => x.StrykerAgrees == true),
                kind.Count(x => x.StrykerAgrees == false),
                kind.Count(x => x.StrykerAgrees == null));
    }

    private static ReportedTests Read(
        StrykerMutationResults report,
        IReadOnlyList<Place> tests,
        IReadOnlyList<Place> sources,
        IReadOnlySet<int> sourceIds)
    {
        // A test with several cases has an id for each.
        var memberOfTest = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (path, file) in report.testFiles ?? [])
        {
            var inFile = tests.Where(x => IsIn(x, path, report.projectRoot)).ToList();
            if (inFile.Count == 0) continue;
            foreach (var test in file.tests ?? [])
                if (test.location?.start is { } start && At(inFile, start.line) is { } place)
                    memberOfTest[test.id] = place.MemberId;
        }

        var ranSomething = new HashSet<int>();
        var mutants = new Dictionary<int, List<HashSet<int>?>>();
        foreach (var (path, file) in report.files ?? [])
        {
            var inFile = sources.Where(x => IsIn(x, path, report.projectRoot)).ToList();
            foreach (var mutant in file.mutants ?? [])
            {
                // A static mutant runs when its class is first used, so any test can have run it.
                if (mutant.@static || !TestedStatuses.Contains(mutant.status ?? string.Empty)) continue;

                var ids = mutant.coveredBy ??
                          (string.Equals(mutant.status, "NoCoverage", StringComparison.OrdinalIgnoreCase) ? [] : null);
                // Tests that can't be found in the code are left out. Compare answers only for tests that were found.
                var ranBy = ids?.Where(memberOfTest.ContainsKey).Select(x => memberOfTest[x]).ToHashSet();
                if (ranBy != null) ranSomething.UnionWith(ranBy);

                if (At(inFile, mutant.location?.start?.line ?? 0) is not { } place || !sourceIds.Contains(place.MemberId))
                    continue;
                if (!mutants.TryGetValue(place.MemberId, out var known)) mutants[place.MemberId] = known = [];
                known.Add(ranBy);
            }
        }

        return new ReportedTests(ranSomething, mutants);
    }

    private static bool IsIn(Place place, string reportedPath, string projectRoot)
    {
        return MutationTestingReportRepository.PathsMatch(place.FilePath, reportedPath, projectRoot ?? string.Empty);
    }

    /// <param name="line">Counted from 1, as Stryker does. TestMap counts from 0.</param>
    private static Place? At(IEnumerable<Place> places, int line)
    {
        return places
            .Where(x => x.Location.StartLineNumber <= line - 1 && line - 1 <= x.Location.EndLineNumber)
            .OrderBy(x => x.Location.EndLineNumber - x.Location.StartLineNumber)
            .ThenBy(x => x.MemberId)
            .FirstOrDefault();
    }

    private sealed record Place(int MemberId, bool IsTest, string FilePath, Location Location);

    /// <param name="RanSomething">The tests that ran at least one mutant of the report.</param>
    /// <param name="Mutants">For each method and each of its mutants the tests that ran it, or null when it isn't known.</param>
    private sealed record ReportedTests(
        IReadOnlySet<int> RanSomething, IReadOnlyDictionary<int, List<HashSet<int>?>> Mutants)
    {
        /// <summary>The part of the method's mutants that the test ran, or null when the report doesn't say.</summary>
        public double? Compare(int sourceMemberId, int testMemberId)
        {
            // A test that ran no mutant at all may have been left out of the run, or not be found in the report.
            if (!RanSomething.Contains(testMemberId) || !Mutants.TryGetValue(sourceMemberId, out var mutants)) return null;

            var known = mutants.OfType<HashSet<int>>().ToList();
            var reached = known.Count(x => x.Contains(testMemberId));
            // With an unknown list among them, "none" would be a guess.
            return reached == 0 && known.Count < mutants.Count ? null : (double)reached / known.Count;
        }
    }
}
