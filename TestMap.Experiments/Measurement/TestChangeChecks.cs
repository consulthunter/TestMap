using Microsoft.EntityFrameworkCore;
using TestMap.App;
using TestMap.Experiments.Rules;
using TestMap.Experiments.Tasks;
using TestMap.Models.Code;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef;
using TestMap.Services.StaticAnalysis.Enrichment;

namespace TestMap.Experiments.Measurement;

/// <summary>
/// Looks at what the change of existing tests did and what it kept, one condition at a time. Nothing here says what an attempt
/// is worth: that is up to the task.
/// </summary>
public sealed class TestChangeChecks(ProjectContext context, TestMapDbContext database)
{
    private const int NamedAtMost = 5;
    private static readonly string[] Found = ["Killed", "Timeout"];

    /// <param name="testRunId">The run with the patch. Null when there is none, and then nothing is known about lines and mutants.</param>
    /// <returns>Nothing for a task that only adds tests.</returns>
    public async Task<IReadOnlyList<AttemptCheck>> CheckAsync(
        PatchToMeasure patch, PatchCode code, int? testRunId, CancellationToken cancellationToken = default)
    {
        if (patch.Change is not { } change) return [];

        List<AttemptCheck> checks = change.Group is { } group
            ? await CheckGroupAsync(patch, group, code, testRunId, cancellationToken)
            : await CheckTestAsync(patch, change, code, cancellationToken);
        checks.Add(CheckFiles(patch));
        checks.Add(await CheckLinesAsync(patch.BaselineTestRunId, testRunId, cancellationToken));
        checks.Add(await CheckMutantsAsync(patch.BaselineTestRunId, testRunId, cancellationToken));
        return checks;
    }

    private async Task<List<AttemptCheck>> CheckTestAsync(
        PatchToMeasure patch, TestChange change, PatchCode code, CancellationToken cancellationToken)
    {
        var changed = code.Changed.FirstOrDefault(x => x.BaselineMemberId == change.TestMemberId)?.Now.MemberId;
        // One that the patch left alone is there under its old number.
        var target = changed ?? (code.Seen.Contains(change.TestMemberId) ? change.TestMemberId : (int?)null);
        return code.Seen.Count == 0
            ? [.. new[] { TestChangeRules.SmellGone, TestChangeRules.NoNewSmell, TestChangeRules.TestsKept, TestChangeRules.AssertionsKept }
                .Select(x => Unknown(x, "The code with the patch couldn't be read."))]
            :
            [
                .. await CheckSmellsAsync(change.TestMemberId, change.Smells, target, code, cancellationToken),
                await CheckTestsAsync(patch.Candidate.TestProjectPath, change.TestMemberId, code, cancellationToken),
                await CheckAssertionsAsync(change.TestMemberId, target, code, cancellationToken)
            ];
    }

    private async Task<List<AttemptCheck>> CheckGroupAsync(
        PatchToMeasure patch, IReadOnlyList<int> group, PatchCode code, int? testRunId, CancellationToken cancellationToken)
    {
        if (code.Seen.Count == 0)
            return [.. new[] { TestGroupRules.GroupSmaller, TestGroupRules.OtherTestsKept }
                .Select(x => Unknown(x, "The code with the patch couldn't be read."))];

        var changed = code.Changed.ToLookup(x => x.BaselineMemberId, x => x.Now.MemberId);
        var left = group.Where(x => code.Seen.Contains(x) || changed[x].Any()).ToList();
        var after = left.Count + code.OnlyAdded.Count;
        List<AttemptCheck> checks =
        [
            new(TestGroupRules.GroupSmaller, after < group.Count, group.Count, after,
                after < group.Count ? string.Empty : "There are as many test methods as before, or more."),
            await CheckOtherTestsAsync(patch.Candidate.TestProjectPath, group, code, cancellationToken)
        ];

        // The results of a test that the patch changed can be linked to its old row or to its new one.
        var now = left.Concat(left.SelectMany(x => changed[x])).Concat(code.OnlyAdded.Select(x => x.MemberId)).ToHashSet();
        if (await FindCasesAsync(patch.BaselineTestRunId, group.ToHashSet(), cancellationToken) is { } casesBefore &&
            await FindCasesAsync(testRunId, now, cancellationToken) is { } casesAfter)
        {
            checks.Add(new AttemptCheck(TestGroupRules.TestCases, null, casesBefore.Count, casesAfter.Count));
            checks.Add(new AttemptCheck(
                TestGroupRules.RunningTime, null, Math.Round(casesBefore.Time.TotalMilliseconds, 2),
                Math.Round(casesAfter.Time.TotalMilliseconds, 2)));
        }

        if (File.Exists(patch.Candidate.TestFilePath))
            checks.Add(new AttemptCheck(
                TestGroupRules.TestFileLines, null, CountLines(patch.Candidate.TestFileContents),
                CountLines(await File.ReadAllTextAsync(patch.Candidate.TestFilePath, cancellationToken))));
        return checks;
    }

    private static int CountLines(string code)
    {
        return code.Split('\n').Count(x => !string.IsNullOrWhiteSpace(x));
    }

    /// <returns>How many results the run has for these tests, and how long they took. Null without a run.</returns>
    private async Task<(int Count, TimeSpan Time)?> FindCasesAsync(
        int? testRunId, IReadOnlySet<int> tests, CancellationToken cancellationToken)
    {
        if (testRunId == null) return null;
        var times = await database.TestResults.AsNoTracking()
            .Where(x => x.TestRunId == testRunId && x.MethodId != null && EF.Parameter(tests).Contains(x.MethodId.Value))
            .Select(x => x.Duration)
            .ToListAsync(cancellationToken);
        return (times.Count, times.Aggregate(TimeSpan.Zero, (sum, x) => sum + x));
    }

    private async Task<AttemptCheck> CheckOtherTestsAsync(
        string testProjectPath, IReadOnlyList<int> group, PatchCode code, CancellationToken cancellationToken)
    {
        var others = (await FindTestsAsync(testProjectPath, cancellationToken)).Where(x => !group.Contains(x.Id)).ToList();
        var changed = code.Changed.Select(x => x.BaselineMemberId).ToHashSet();
        var notThere = others.Where(x => !code.Seen.Contains(x.Id)).ToLookup(x => changed.Contains(x.Id), x => x.Name);
        return new AttemptCheck(
            TestGroupRules.OtherTestsKept, notThere.Count == 0, others.Count, others.Count - notThere.Sum(x => x.Count()),
            string.Join(' ', new[]
            {
                notThere[false].Any() ? $"Gone: {Name(notThere[false])}." : string.Empty,
                notThere[true].Any() ? $"Changed: {Name(notThere[true])}." : string.Empty
            }.Where(x => x.Length > 0)));
    }

    private async Task<AttemptCheck[]> CheckSmellsAsync(
        int testId, IReadOnlyList<string> toRemove, int? target, PatchCode code, CancellationToken cancellationToken)
    {
        if (target is not { } targetId)
        {
            const string gone = "The test isn't there any more.";
            return [Unknown(TestChangeRules.SmellGone, gone), Unknown(TestChangeRules.NoNewSmell, gone)];
        }

        var now = code.Changed.Select(x => x.Now.MemberId).Concat(code.OnlyAdded.Select(x => x.MemberId)).Append(targetId).ToHashSet();
        var rows = await (
                from test in database.Members.AsNoTracking()
                join type in database.Objects.AsNoTracking() on test.ObjectEntityId equals type.Id
                join file in database.Files.AsNoTracking() on type.FileId equals file.Id
                where EF.Parameter(now).Contains(test.Id)
                select new { test, TypeName = type.Name, file.FilePath })
            .ToListAsync(cancellationToken);
        var smells = rows.ToDictionary(x => x.test.Id, x => code.Smells
            .Where(smell => smell.TypeName == x.TypeName && smell.MethodName == x.test.Name &&
                            smell.Path == TestSmellService.NormalizePath(x.FilePath) &&
                            // Overloads share a name. The lines of a row of the repository are those from before the patch.
                            (x.test.OriginKind == MemberOrigin.Baseline ||
                             (smell.Line >= x.test.Location.StartLineNumber && smell.Line <= x.test.Location.EndLineNumber)))
            .Select(smell => smell.SmellId)
            .ToHashSet());

        var earlierIds = code.Changed.Select(x => x.BaselineMemberId).Append(testId).ToHashSet();
        var earlier = (await database.TestSmells.AsNoTracking()
                .Where(x => x.MemberId != null && EF.Parameter(earlierIds).Contains(x.MemberId.Value))
                .Select(x => new { Test = x.MemberId!.Value, x.SmellId })
                .ToListAsync(cancellationToken))
            .ToLookup(x => x.Test, x => x.SmellId);

        var ownTests = code.OnlyAdded.Select(x => (Id: x.MemberId, x.Name))
            .Prepend((Id: targetId, Name: rows.Single(x => x.test.Id == targetId).test.Name))
            .ToList();
        var left = ownTests
            .SelectMany(x => smells[x.Id].Intersect(toRemove).Select(smell => (Smell: smell, x.Name)))
            .ToList();
        var added = ownTests.Select(x => (x.Id, x.Name, Before: testId))
            .Concat(code.Changed
                .Where(x => x.BaselineMemberId != testId)
                .Select(x => (Id: x.Now.MemberId, x.Now.Name, Before: x.BaselineMemberId)))
            .SelectMany(x => smells[x.Id].Except(earlier[x.Before]).Select(smell => (Smell: smell, x.Name)))
            .ToList();
        return
        [
            new AttemptCheck(
                TestChangeRules.SmellGone, left.Count == 0, toRemove.Count, left.Select(x => x.Smell).Distinct().Count(),
                left.Count == 0 ? string.Empty : $"Still there: {Name(left.Select(x => $"{x.Smell} in {x.Name}"))}."),
            new AttemptCheck(
                TestChangeRules.NoNewSmell, added.Count == 0, 0, added.Count,
                added.Count == 0 ? string.Empty : $"New: {Name(added.Select(x => $"{x.Smell} in {x.Name}"))}.")
        ];
    }

    private async Task<AttemptCheck> CheckTestsAsync(
        string testProjectPath, int testId, PatchCode code, CancellationToken cancellationToken)
    {
        var tests = await FindTestsAsync(testProjectPath, cancellationToken);
        var changed = code.Changed.Select(x => x.BaselineMemberId).ToHashSet();
        var gone = tests.Where(x => !code.Seen.Contains(x.Id) && !changed.Contains(x.Id))
            .OrderByDescending(x => x.Id == testId)
            .ToList();
        return new AttemptCheck(
            TestChangeRules.TestsKept, gone.Count == 0, tests.Count, tests.Count - gone.Count,
            gone.Count == 0 ? string.Empty : $"Gone: {Name(gone.Select(x => x.Name))}.");
    }

    /// <summary>The tests that the repository has in this project.</summary>
    private async Task<IReadOnlyList<(int Id, string Name)>> FindTestsAsync(string testProjectPath, CancellationToken cancellationToken)
    {
        var projectId = await FindProjectIdAsync(testProjectPath, cancellationToken);
        var tests = await (
                from test in database.Members.AsNoTracking()
                join type in database.Objects.AsNoTracking() on test.ObjectEntityId equals type.Id
                join file in database.Files.AsNoTracking() on type.FileId equals file.Id
                where file.CSharpProjectId == projectId && test.IsTestMember && test.Kind == "method" &&
                      test.OriginKind == MemberOrigin.Baseline
                select new { test.Id, test.Name })
            .ToListAsync(cancellationToken);
        return tests.Select(x => (x.Id, x.Name)).ToList();
    }

    private async Task<AttemptCheck> CheckAssertionsAsync(
        int testId, int? target, PatchCode code, CancellationToken cancellationToken)
    {
        var now = code.OnlyAdded.Select(x => x.MemberId).ToHashSet();
        if (target is { } id) now.Add(id);
        var counted = await database.TestAssertionStrengths.AsNoTracking()
            .Where(x => x.MemberId == testId || (x.MemberId != null && EF.Parameter(now).Contains(x.MemberId.Value)))
            .ToDictionaryAsync(x => x.MemberId!.Value, x => x.AssertionCount, cancellationToken);
        if (!counted.TryGetValue(testId, out var before))
            return Unknown(TestChangeRules.AssertionsKept, "The assertions of the test weren't counted before.");

        var after = now.Sum(x => counted.GetValueOrDefault(x));
        return new AttemptCheck(
            TestChangeRules.AssertionsKept, after > 0 || before == 0, before, after,
            after == 0 && before > 0 ? "No assertion is left."
            : after < before ? "There are fewer. What they checked is what the mutants show."
            : string.Empty);
    }

    private AttemptCheck CheckFiles(PatchToMeasure patch)
    {
        var root = context.Project.DirectoryPath ?? string.Empty;
        var testFile = Path.GetRelativePath(root, patch.Candidate.TestFilePath).Replace('\\', '/');
        var others = patch.ChangedFiles
            .Select(x => x.Replace('\\', '/'))
            .Where(x => !x.Equals(testFile, StringComparison.OrdinalIgnoreCase) &&
                        (ToolAttemptMeasurement.IsTestFile(x) || ToolAttemptMeasurement.IsProductionFile(x) ||
                         ToolAttemptMeasurement.IsProjectFile(x)))
            .ToList();
        return new AttemptCheck(
            TestChangeRules.OnlyTestClass, others.Count == 0, 0, others.Count,
            others.Count == 0 ? string.Empty : $"Also changed: {Name(others)}.");
    }

    private async Task<AttemptCheck> CheckLinesAsync(
        int? beforeRunId, int? afterRunId, CancellationToken cancellationToken)
    {
        const string name = TestChangeRules.LinesKept;
        var before = await FindCoverageAsync(beforeRunId, cancellationToken);
        var after = await FindCoverageAsync(afterRunId, cancellationToken);
        if (before == null || after == null)
            return Unknown(name, before == null ? "Coverage wasn't measured before." : "Coverage wasn't measured with the patch.");
        if (before.Scope != after.Scope) return Unknown(name, "Coverage was measured for another scope before.");

        var lost = new List<string>();
        var missing = new List<string>();
        foreach (var (key, was) in before.Methods)
        {
            if (!after.Methods.TryGetValue(key, out var now))
            {
                if (was.Covered > 0) missing.Add(was.Name);
                continue;
            }

            lost.AddRange(now.NotRun.Except(was.NotRun).Order().Select(x => $"{was.Name}, line {x + 1} of it"));
        }

        return Kept(
            name, lost, missing, before.Methods.Values.Sum(x => x.Covered), after.Methods.Values.Sum(x => x.Covered),
            "Not run any more", "Methods without coverage now");
    }

    private async Task<AttemptCheck> CheckMutantsAsync(
        int? beforeRunId, int? afterRunId, CancellationToken cancellationToken)
    {
        const string name = TestChangeRules.MutantsKept;
        var before = await FindMutantsAsync(beforeRunId, cancellationToken);
        var after = await FindMutantsAsync(afterRunId, cancellationToken);
        if (before == null || after == null)
            return Unknown(name, before == null ? "No mutant was tried before." : "No mutant was tried with the patch.");
        if (before.Scope != after.Scope) return Unknown(name, "The mutants were those of another scope before.");

        var killed = before.Status.Where(x => x.Value).Select(x => x.Key).ToList();
        var lost = killed.Where(x => after.Status.TryGetValue(x, out var still) && !still).ToList();
        var missing = killed.Where(x => !after.Status.ContainsKey(x)).ToList();
        var shown = lost.Concat(missing).ToHashSet();
        var names = await (
                from mutant in database.Mutants.AsNoTracking()
                join method in database.Members.AsNoTracking() on mutant.MemberId equals method.Id into methods
                from method in methods.DefaultIfEmpty()
                where EF.Parameter(shown).Contains(mutant.Id)
                select new { mutant.Id, mutant.MutatorName, Method = method == null ? null : method.Name })
            .ToDictionaryAsync(
                x => x.Id, x => $"{x.MutatorName}{(x.Method == null ? string.Empty : $" in {x.Method}")} (mutant {x.Id})",
                cancellationToken);
        return Kept(
            name, lost.Select(x => names[x]).ToList(), missing.Select(x => names[x]).ToList(), killed.Count,
            after.Status.Count(x => x.Value), "Not killed any more", "Mutants that weren't tried now");
    }

    private static AttemptCheck Kept(
        string name, IReadOnlyCollection<string> lost, IReadOnlyCollection<string> missing, int before, int after,
        string lostTitle, string missingTitle)
    {
        var held = lost.Count > 0 ? false : missing.Count > 0 ? (bool?)null : true;
        var detail = string.Join(' ', new[]
        {
            lost.Count > 0 ? $"{lostTitle}: {Name(lost)}." : string.Empty,
            missing.Count > 0 ? $"{missingTitle}: {Name(missing)}." : string.Empty
        }.Where(x => x.Length > 0));
        return new AttemptCheck(name, held, before, after, detail);
    }

    /// <summary>The coverage of production code in a run, method by method. Lines are counted from the method's first one.</summary>
    private async Task<MeasuredCoverage?> FindCoverageAsync(int? testRunId, CancellationToken cancellationToken)
    {
        if (testRunId == null) return null;
        var report = await database.CoverageReports.AsNoTracking()
            .Where(x => x.TestRunId == testRunId && x.HasUsableCoverage && x.MeasurementPolicyVersion == "coverage-integrity-v1")
            .OrderByDescending(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (report == null) return null;

        var methods = await (
                from coverage in database.MemberCoverages.AsNoTracking()
                join member in database.Members.AsNoTracking() on coverage.MemberId equals member.Id
                join type in database.Objects.AsNoTracking() on member.ObjectEntityId equals type.Id
                join file in database.Files.AsNoTracking() on type.FileId equals file.Id
                join project in database.CSharpProjects.AsNoTracking() on file.CSharpProjectId equals project.Id
                where coverage.CoverageReportId == report.Id && coverage.AttributionStatus == "Mapped" &&
                      !project.IsTestProject && !member.IsTestMember
                select new { Coverage = coverage, MemberName = member.Name })
            .ToListAsync(cancellationToken);
        var gaps = (await (
                    from gap in database.CoverageGaps.AsNoTracking()
                    join coverage in database.MemberCoverages.AsNoTracking() on gap.MemberCoverageId equals coverage.Id
                    where coverage.CoverageReportId == report.Id && gap.Hits == 0
                    select new { gap.MemberCoverageId, gap.LineNumber })
                .ToListAsync(cancellationToken))
            .ToLookup(x => x.MemberCoverageId, x => x.LineNumber);
        return new MeasuredCoverage(
            new Scope(report.ScopeKind, report.SourceProjectId, report.TestProjectId, report.TargetFramework),
            methods
                // The two halves of a property share its number, and each has lines of its own.
                .GroupBy(x => (x.Coverage.MemberId!.Value, x.Coverage.Name, x.Coverage.Signature))
                .ToDictionary(x => x.Key, x => new MeasuredMethod(
                    x.First().MemberName,
                    x.Sum(y => y.Coverage.LinesCovered),
                    x.SelectMany(y => gaps[y.Coverage.Id].Select(line => line - (y.Coverage.FirstLine ?? 0))).ToHashSet())));
    }

    private async Task<TriedMutants?> FindMutantsAsync(int? testRunId, CancellationToken cancellationToken)
    {
        if (testRunId == null) return null;
        var report = await database.MutationTestingReports.AsNoTracking()
            .Where(x => x.TestRunId == testRunId)
            .OrderByDescending(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (report == null) return null;

        var results = await database.MutantResults.AsNoTracking()
            .Where(x => x.MutationTestingReportId == report.Id)
            .Select(x => new { x.MutantId, x.Status })
            .ToListAsync(cancellationToken);
        return new TriedMutants(
            new Scope(report.ScopeKind, report.SourceProjectId, report.TestProjectId, report.TargetFramework),
            results.GroupBy(x => x.MutantId).ToDictionary(x => x.Key, x => x.Any(y => Found.Contains(y.Status))));
    }

    private async Task<int?> FindProjectIdAsync(string projectPath, CancellationToken cancellationToken)
    {
        var path = Path.GetFullPath(projectPath);
        return (await database.CSharpProjects.AsNoTracking().Select(x => new { x.Id, x.FilePath }).ToListAsync(cancellationToken))
            .FirstOrDefault(x => string.Equals(Path.GetFullPath(x.FilePath), path, StringComparison.OrdinalIgnoreCase))?.Id;
    }

    private static AttemptCheck Unknown(string name, string why)
    {
        return new AttemptCheck(name, null, Detail: why);
    }

    private static string Name(IEnumerable<string> things)
    {
        var all = things.Distinct().ToList();
        return string.Join(", ", all.Take(NamedAtMost)) +
               (all.Count > NamedAtMost ? $" and {all.Count - NamedAtMost} more" : string.Empty);
    }

    private sealed record Scope(string Kind, int? SourceProjectId, int? TestProjectId, string TargetFramework);

    /// <param name="NotRun">The lines that no test ran, counted from the first line of the method.</param>
    private sealed record MeasuredMethod(string Name, int Covered, IReadOnlySet<int> NotRun);

    private sealed record MeasuredCoverage(
        Scope Scope, IReadOnlyDictionary<(int Member, string Name, string Signature), MeasuredMethod> Methods);

    /// <param name="Status">For each mutant, whether the tests found it.</param>
    private sealed record TriedMutants(Scope Scope, IReadOnlyDictionary<int, bool> Status);
}
