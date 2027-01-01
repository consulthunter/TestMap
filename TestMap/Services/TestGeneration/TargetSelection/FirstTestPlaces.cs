using Microsoft.EntityFrameworkCore;
using TestMap.Models.Code;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef;
using TestMap.Rules;

namespace TestMap.Services.TestGeneration.TargetSelection;

/// <summary>Where the first test of a method goes.</summary>
/// <param name="ExampleTestMemberId">A test that shows how the project writes them. It doesn't test the method.</param>
/// <param name="IsInTestClass">
/// Whether the example tests another method of the same type, so that the new test goes into its class. Otherwise it gets a
/// file of its own in the example's project.
/// </param>
public sealed record FirstTestPlace(int ExampleTestMemberId, bool IsInTestClass);

/// <summary>Finds a place for the first test of a method, from what the repository's own tests showed.</summary>
public sealed class FirstTestPlaces
{
    public const string NoReference = "No test project refers to its project.";
    public const string NoPassingTest = "No test passed in the test projects that refer to its project.";

    private readonly Dictionary<int, TestProject> _testProjects;

    /// <summary>For each project, the ones that refer to it.</summary>
    private readonly ILookup<int, int> _referredBy;

    /// <summary>For each type of production code, the tests that surely call one of its methods.</summary>
    private readonly ILookup<(int ProjectId, string TypeId), int> _testsOfType;

    private readonly HashSet<(int ProjectId, string Path)> _files;
    private readonly HashSet<(int ProjectId, string Name)> _types;

    private FirstTestPlaces(
        Dictionary<int, TestProject> testProjects,
        ILookup<int, int> referredBy,
        ILookup<(int ProjectId, string TypeId), int> testsOfType,
        HashSet<(int ProjectId, string Path)> files,
        HashSet<(int ProjectId, string Name)> types)
    {
        _files = files;
        _types = types;
        _testProjects = testProjects;
        _referredBy = referredBy;
        _testsOfType = testsOfType;
    }

    /// <param name="recordedBefore">Ignores runs after this time, as the rest of a prompt does. Null for the newest run.</param>
    public static async Task<FirstTestPlaces> LoadAsync(
        TestMapDbContext database, DateTime? recordedBefore, CancellationToken cancellationToken)
    {
        var run = await database.TestRuns.AsNoTracking()
            .Where(x => x.ReportRole == TestReportRole.RepositoryBaseline)
            .Where(x => recordedBefore == null || x.CreatedAt <= recordedBefore)
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .Select(x => (int?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);
        var passed = (await database.TestResults.AsNoTracking()
                .Where(x => x.TestRunId == run && x.MethodId != null)
                .Select(x => new { MethodId = x.MethodId!.Value, x.Outcome })
                .ToListAsync(cancellationToken))
            .GroupBy(x => x.MethodId)
            .Where(x => x.All(result => result.Outcome.Equals("Passed", StringComparison.OrdinalIgnoreCase)))
            .Select(x => x.Key)
            .ToHashSet();

        var tests = (await (
                    from member in database.Members.AsNoTracking()
                    join type in database.Objects.AsNoTracking() on member.ObjectEntityId equals type.Id
                    join file in database.Files.AsNoTracking() on type.FileId equals file.Id
                    where member.IsTestMember && member.Kind == "method" && type.IsTestObject
                          && member.OriginKind == MemberOrigin.Baseline
                    select new PassedTest(member.Id, member.Signature, type.Signature, file.CSharpProjectId))
                .ToListAsync(cancellationToken))
            .Where(x => passed.Contains(x.MemberId))
            .ToLookup(x => x.ProjectId);
        var testProjects = (await database.CSharpProjects.AsNoTracking()
                .Where(x => x.IsTestProject)
                .Select(x => new { x.Id, x.FilePath })
                .ToListAsync(cancellationToken))
            .ToDictionary(x => x.Id, x => new TestProject(x.Id, x.FilePath.Replace('\\', '/'), tests[x.Id].ToList()));

        var references = await database.ProjectReferences.AsNoTracking().ToListAsync(cancellationToken);
        var links = await (
                from link in database.SourceTestMappings.AsNoTracking()
                join member in database.Members.AsNoTracking() on link.SourceMemberId equals member.Id
                join type in database.Objects.AsNoTracking() on member.ObjectEntityId equals type.Id
                join file in database.Files.AsNoTracking() on type.FileId equals file.Id
                where link.LinkKind != LinkKind.Possible
                select new { file.CSharpProjectId, type.Signature, link.TestMemberId })
            .Distinct()
            .ToListAsync(cancellationToken);
        var files = await (
                from file in database.Files.AsNoTracking()
                join project in database.CSharpProjects.AsNoTracking() on file.CSharpProjectId equals project.Id
                where project.IsTestProject && file.OriginKind == MemberOrigin.Baseline
                select new { file.CSharpProjectId, file.FilePath })
            .ToListAsync(cancellationToken);
        var types = await (
                from type in database.Objects.AsNoTracking()
                join file in database.Files.AsNoTracking() on type.FileId equals file.Id
                join project in database.CSharpProjects.AsNoTracking() on file.CSharpProjectId equals project.Id
                where project.IsTestProject && type.OriginKind == MemberOrigin.Baseline
                select new { file.CSharpProjectId, type.Namespace, type.Name })
            .ToListAsync(cancellationToken);
        return new FirstTestPlaces(
            testProjects,
            references.ToLookup(x => x.ReferencedProjectId, x => x.ProjectId),
            links.ToLookup(x => (x.CSharpProjectId, x.Signature), x => x.TestMemberId),
            files.Select(x => (x.CSharpProjectId, KeyOf(x.FilePath))).ToHashSet(),
            types.Select(x => (x.CSharpProjectId, $"{x.Namespace}.{x.Name}")).ToHashSet());
    }

    /// <summary>A name for the file and the class that the repository itself doesn't have. What attempts left behind doesn't count.</summary>
    public (string Path, string ClassName) FindFreeName(int projectId, string path, string testNamespace, string className)
    {
        for (var number = 1;; number++)
        {
            var suffix = number == 1 ? string.Empty : $"{number}";
            var file = Path.Combine(
                Path.GetDirectoryName(path) ?? string.Empty, $"{Path.GetFileNameWithoutExtension(path)}{suffix}.cs");
            if (!_files.Contains((projectId, KeyOf(file))) &&
                !_types.Contains((projectId, $"{testNamespace}.{className}{suffix}")))
                return (file, className + suffix);
        }
    }

    /// <summary>Windows doesn't tell two paths apart by their case.</summary>
    private static string KeyOf(string path)
    {
        return Path.GetFullPath(path).ToUpperInvariant();
    }

    /// <param name="typeId">The compiler's id of the type with the method.</param>
    /// <param name="problem">Why there is no place. Empty when there is one.</param>
    [Rule(RuleGroup.Selection, 7, "first-test", "Where does the first test of a method go?",
        Steps =
        [
            "Only a test project that refers to the method's project can hold it, also when it does so through other projects, and " +
            "only one with a test that passed in the run of the repository's own tests. Without one there is no place.",
            "**The project:** first one that already tests other methods of the same type, then the one with the fewest projects in " +
            "between, then one whose name begins with the name of the method's project, then the first by path.",
            "**The file:** the class there that has the most tests for the type, when there is one. Otherwise a new file, in the " +
            "folder that matches the one of the method's file, named after that file: `Order.cs` gives `OrderTests.cs`. A number is " +
            "added when the repository already has a file or a class of that name.",
            "**The example for the style** is a test of that class or else of that project, the first by the compiler's id. The " +
            "prompt says that it isn't a test of the method."
        ],
        Notes =
        [
            "Models and agents get the same place. An agent can choose another one, and its tests count all the same.",
            "For a model, a new file starts with the `using` lines of the example's file and an empty class. An agent makes it " +
            "itself. Either way it is gone after the attempt.",
            "`generate-tests` uses this rule too, for every method without an [example](#example-test)."
        ],
        Recorded = "`candidate_inventory.ineligibility_reason`, when there is no place")]
    public FirstTestPlace? Find(int projectId, string projectPath, string typeId, out string problem)
    {
        var near = TestProjectsOf(projectId);
        problem = near.Count == 0 ? NoReference : NoPassingTest;
        var ofType = _testsOfType[(projectId, typeId)].ToHashSet();
        var name = Path.GetFileNameWithoutExtension(projectPath.Replace('\\', '/'));
        var best = near
            .Where(x => x.Project.Passed.Count > 0)
            .OrderByDescending(x => x.Project.Passed.Any(test => ofType.Contains(test.MemberId)))
            .ThenBy(x => x.Distance)
            .ThenByDescending(x => Path.GetFileName(x.Project.Path).StartsWith(name + ".", StringComparison.OrdinalIgnoreCase))
            .ThenBy(x => x.Project.Path, StringComparer.Ordinal)
            .FirstOrDefault();
        if (best.Project == null) return null;

        problem = string.Empty;
        var inClass = best.Project.Passed
            .Where(x => ofType.Contains(x.MemberId))
            .GroupBy(x => x.TypeId)
            .OrderByDescending(x => x.Count())
            .ThenBy(x => x.Key, StringComparer.Ordinal)
            .FirstOrDefault();
        var example = (inClass ?? best.Project.Passed.AsEnumerable()).MinBy(x => x.Id, StringComparer.Ordinal)!;
        return new FirstTestPlace(example.MemberId, inClass != null);
    }

    /// <returns>The test projects that refer to this one, with the number of references in between.</returns>
    private List<(TestProject Project, int Distance)> TestProjectsOf(int projectId)
    {
        var found = new List<(TestProject, int)>();
        var seen = new HashSet<int> { projectId };
        var next = new List<int> { projectId };
        for (var distance = 1; next.Count > 0; distance++)
        {
            next = next.SelectMany(x => _referredBy[x]).Where(seen.Add).ToList();
            found.AddRange(next.Where(_testProjects.ContainsKey).Select(x => (_testProjects[x], distance)));
        }

        return found;
    }

    private sealed record TestProject(int Id, string Path, IReadOnlyList<PassedTest> Passed);

    private sealed record PassedTest(int MemberId, string Id, string TypeId, int ProjectId);
}
