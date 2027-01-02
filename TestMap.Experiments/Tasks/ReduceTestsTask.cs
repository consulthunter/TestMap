using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TestMap.Experiments.RedundantTests;
using TestMap.Experiments.Rules;
using TestMap.Experiments.Selection;
using TestMap.Generation;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Services.StaticAnalysis;
using TestMap.Services.TestExecution.Images;

namespace TestMap.Experiments.Tasks;

/// <summary>Has a group of tests made smaller, of which some do nothing that the others don't do.</summary>
public sealed class ReduceTestsTask : ITaskDefinition
{
    /// <summary>The database has room for 500. A longer name ends with a checksum of all of it.</summary>
    private const int NameAtMost = 480;

    public string Name => TaskNames.ReduceTests;
    public int Version => 1;

    public TaskDescription Description { get; } = new(
        "Make a group of tests smaller, some of which add nothing to the others, by removing, merging or parameterizing them.",
        "A group of tests of one class that [test-group](#test-group) makes of the [redundant tests](#redundant-test).",
        "The tests of the group, and helper methods of their class. A model's answer takes the place of the whole group. An agent " +
        "is told to leave everything else alone, and `other-tests-kept` and `only-test-class` say whether it did. The approach " +
        "`Deletion` asks no model: it takes out the tests that can go, once for each group, for comparison.",
        "Every test passes, the group has fewer tests, no other test changed, and no covered line or killed mutant is lost: " +
        "[group-outcome](#group-outcome).");

    public SubjectKind WorksOn => SubjectKind.TestGroup;
    public bool OnlyInExperiments => true;
    public IReadOnlySet<CandidateSetting> CandidateSettings { get; } = new HashSet<CandidateSetting>();

    public TaskChanges MayChange { get; } = new(
        TestActionExecutorMode.ReplaceTestGroup,
        new HashSet<TestGenerationApproach> { TestGenerationApproach.Naive, TestGenerationApproach.Deletion },
        "make the group of tests smaller, so that fewer test methods check everything that the group checks now. You can remove " +
        "a test that adds nothing, merge tests, or turn several into one with a case for each.",
        "Change only the target tests and helper methods of their test class. Do not change another test, and do not change " +
        "production code.",
        [
            "The group needs fewer test methods than it has now.",
            "Together they have to find every mistake that they find now, and run every line that they run now.",
            "Change only the tests of the group. Every other test of the class stays as it is.",
            "Keep the tests easy to read: a name says what is checked, and unrelated checks don't go into one test.",
            "Do not change production code or project files."
        ]);

    public string NotFoundReason => "no such group of redundant tests was found.";

    public async Task<IReadOnlyList<CandidateMethod>> FindCandidatesAsync(
        CandidateSearch search, CancellationToken cancellationToken = default)
    {
        var redundant = await FindRedundantAsync(search.Database, search.Flaky, cancellationToken);
        var ids = redundant.Values.SelectMany(x => x.ReplacedBy.Select(y => y.Id)).Concat(redundant.Keys).ToHashSet();
        var tests = await LoadAsync(search.Database, ids, cancellationToken);
        var groups = TestGroupRules.Group(redundant.Values.Select(x => new RedundantTest(
                x.Test.Id,
                // A test of another class isn't changed by the attempt, so it can take a place without being in the group.
                x.ReplacedBy.Select(y => y.Id).Where(y => tests[y].TypeId == tests[x.Test.Id].TypeId).ToList()))
            .ToList());

        var methods = await LinkedMethods.LoadAsync(search.Database, ids, cancellationToken);
        var names = new Dictionary<string, int>(StringComparer.Ordinal);
        return groups
            .Select(group => group.Select(x => tests[x]).OrderBy(x => x.Line).ThenBy(x => x.Id).ToList())
            .Select(group => (Tests: group, Name: NameOf(group)))
            .OrderBy(x => x.Name, StringComparer.Ordinal)
            .ThenBy(x => x.Tests[0].Id)
            .Select(x =>
            {
                // Only groups of overloads can have the same name.
                var same = names[x.Name] = names.GetValueOrDefault(x.Name) + 1;
                var method = methods.Find(x.Tests.Select(y => y.Id).ToList());
                var stays = x.Tests.FirstOrDefault(y => !redundant.ContainsKey(y.Id)) ?? x.Tests[0];
                var candidate = LinkedMethods.Describe(method);
                candidate.SubjectKind = SubjectKind.TestGroup;
                candidate.SubjectName = same == 1 ? x.Name : $"{x.Name} ({same})";
                candidate.SubjectTestMemberIds = x.Tests.Select(y => y.Id).ToList();
                candidate.ExistingTestMemberId = stays.Id;
                candidate.ExistingTestMethodName = stays.Name;
                candidate.LeftOutBecause = TestGroupRules.IneligibilityReason(method != null) is { Length: > 0 } reason ? reason : null;
                return candidate;
            })
            .ToList();
    }

    public string IneligibilityReason(CandidateFacts candidate)
    {
        // The search only finds tests that passed in a baseline and aren't flaky.
        return TestGroupRules.IneligibilityReason(candidate.Candidate.MemberId > 0);
    }

    public async Task<TestChange?> DescribeChangeAsync(
        ExperimentConfig config, TestMapDbContext database, KnownFlakyTests flaky, CandidateMethod candidate,
        CancellationToken cancellationToken = default)
    {
        var redundant = await FindRedundantAsync(database, flaky, cancellationToken);
        var tests = (await LoadAsync(database, candidate.SubjectTestMemberIds.ToHashSet(), cancellationToken)).Values
            .OrderBy(x => x.Line)
            .ThenBy(x => x.Id)
            .ToList();
        if (!tests.Any(x => redundant.ContainsKey(x.Id)))
            throw new InvalidOperationException(
                $"No test of '{candidate.SubjectName}' is redundant any more. The mutants or the flaky tests of the repository " +
                "changed after it was chosen.");

        var problem = string.Join('\n', tests.Select(x => redundant.TryGetValue(x.Id, out var found)
            ? $"- {x.Name} adds nothing: every mutant that it kills or runs is also killed or run by " +
              $"{string.Join(", ", found.ReplacedBy.Select(y => ShortName(y.Name, x.TypeName)))}."
            : $"- {x.Name} is needed."));
        return new TestChange(
            candidate.ExistingTestMemberId!.Value, [],
            new TestToChange(
                candidate.SubjectName!, string.Join("\n\n", tests.Select(x => x.Code)), problem,
                tests.Select(x => new GroupedTest(x.Name, x.Line, x.Code, redundant.ContainsKey(x.Id))).ToList()),
            tests.Select(x => x.Id).ToList());
    }

    public TaskVerdict Judge(AttemptEvidence attempt)
    {
        return TestGroupRules.Outcome(attempt);
    }

    public string? RejectionReason(AttemptEvidence attempt, TestAcceptanceConfig config)
    {
        throw new NotSupportedException($"The task '{Name}' is only for experiments.");
    }

    /// <summary>The tests that can go together, each with those that take its place.</summary>
    private static async Task<Dictionary<int, TestRedundancy>> FindRedundantAsync(
        TestMapDbContext database, KnownFlakyTests flaky, CancellationToken cancellationToken)
    {
        return (await new RedundantTestSearch(database, flaky).FindInRepositoryAsync(cancellationToken))
            .Select(x => x.Result)
            .Where(x => x.CanGo)
            .ToDictionary(x => x.Test.Id);
    }

    private sealed record GroupMember(int Id, string Name, int TypeId, string TypeName, int Line, string Code);

    private static async Task<Dictionary<int, GroupMember>> LoadAsync(
        TestMapDbContext database, IReadOnlySet<int> ids, CancellationToken cancellationToken)
    {
        var rows = await (
                from test in database.Members.AsNoTracking()
                join type in database.Objects.AsNoTracking() on test.ObjectEntityId equals type.Id
                where EF.Parameter(ids).Contains(test.Id)
                select new { Test = test, type.Signature, type.Namespace, TypeName = type.Name })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(x => x.Test.Id, x => new GroupMember(
            x.Test.Id, x.Test.Name, x.Test.ObjectEntityId, TypeId.FullName(x.Signature, x.Namespace, x.TypeName),
            x.Test.Location.StartLineNumber, x.Test.FullString));
    }

    private static string NameOf(IReadOnlyList<GroupMember> tests)
    {
        var name = $"{tests[0].TypeName}: {string.Join(", ", tests.Select(x => x.Name))}";
        if (name.Length <= NameAtMost) return name;

        var checksum = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..12];
        return $"{name[..(NameAtMost - 40)]}... ({tests.Count} tests, {checksum})";
    }

    private static string ShortName(string name, string typeName)
    {
        return name.StartsWith(typeName + ".", StringComparison.Ordinal) ? name[(typeName.Length + 1)..] : name;
    }
}
