using System.Text.RegularExpressions;

namespace TestMap.Rules;

/// <summary>A class of the repository, as the code analysis has it. A partial class has one for each file.</summary>
/// <param name="Bases">The names of its base types, without namespace and type arguments.</param>
/// <param name="Frameworks">The target frameworks that its project lists.</param>
/// <param name="Methods">Its methods, and whether each was found to be a test.</param>
internal sealed record AnalyzedClass(
    string Namespace,
    string Name,
    bool IsAbstract,
    IReadOnlyList<string> Bases,
    string ProjectPath,
    bool IsInTestProject,
    IReadOnlyList<string> Frameworks,
    IReadOnlyList<AnalyzedMethod> Methods);

internal sealed record AnalyzedMethod(int MemberId, string Name, bool IsTest);

/// <summary>A test that only one side has: the code analysis or the run.</summary>
/// <param name="Kind"><see cref="FoundTestRules.RanNotFound"/> or <see cref="FoundTestRules.FoundNotRun"/>.</param>
/// <param name="MemberId">The method in <c>members</c>, or null when the code analysis has none.</param>
internal sealed record TestDifference(string Kind, string Test, string ProjectPath, int? MemberId, string Reason);

/// <param name="Ran">How many test methods gave a result.</param>
/// <param name="RanAndFound">How many of those the code analysis found.</param>
internal sealed record FoundTestComparison(int Ran, int RanAndFound, IReadOnlyList<TestDifference> Differences)
{
    public int FoundNotRun => Differences.Count(x => x.Kind == FoundTestRules.FoundNotRun);

    public string Summary =>
        $"{RanAndFound} of {Ran} test methods that ran were found; {FoundNotRun} were found and gave no result";
}

/// <summary>Holds the tests that TestMap found against the tests that ran.</summary>
internal static partial class FoundTestRules
{
    public const string RuleId = "found-tests";
    public const string RanNotFound = "ran-not-found";
    public const string FoundNotRun = "found-not-run";

    /// <param name="ran">The tests of the run. Only the class and the method count, not the cases.</param>
    [Rule(RuleGroup.Tests, 3, RuleId, "Are the tests that were found the ones that ran?",
        Steps =
        [
            "**The run** is the one of the repository's own tests, in its own image the first of the check. A skipped test " +
            "gives a result too, so it counts as one that ran.",
            "**The same test:** the class and the method have the same name. A test that a class gets from its base class is " +
            "the one of the base class.",
            "**`ran-not-found`:** a test gave a result, and TestMap didn't find it.",
            "**`found-not-run`:** TestMap found a test, and it gave no result."
        ],
        Notes =
        [
            "This only lists. No test is added to the ones that were found, and none is taken away.",
            "Methods with the same name in one class count as one, because the results don't name the parameters.",
            "Results with a name of their own, such as NUnit's `TestName`, don't say which method they belong to. A name that " +
            "could be one of a method is listed as `ran-not-found`. When a class has results that match no method, the reason " +
            "of its tests without a result says so.",
            "TestMap reads the code of a project for one of its target frameworks. A test that another one has, such as after " +
            "`#if NET8_0_OR_GREATER`, isn't found, and the reason says that this can be why.",
            "Without any result there is nothing to compare, and the reason says that."
        ],
        Recorded = "`test_detection_differences`, one row for each such test with its reason, and the counts in " +
                   "`environment_records` under `found-tests`")]
    public static FoundTestComparison Compare(IReadOnlyList<FoundTest> ran, IReadOnlyList<AnalyzedClass> classes)
    {
        var byName = classes.ToLookup(x => x.Name, StringComparer.Ordinal);
        var seen = new HashSet<int>();
        var classesWithUnmatched = new HashSet<string>(StringComparer.Ordinal);
        var differences = new List<TestDifference>();
        var methods = new HashSet<string>(StringComparer.Ordinal);
        var found = 0;

        foreach (var test in ran)
        {
            var (assembly, fullName) = Split(test.IsMethodKnown ? test.Method : test.Name);
            var name = Simplify(fullName);
            if (!test.IsMethodKnown)
            {
                classesWithUnmatched.Add(name.Split(' ')[0]);
                continue;
            }

            if (!methods.Add($"{assembly} {name}")) continue;
            var dot = name.LastIndexOf('.');
            var (className, method) = (name[..dot], name[(dot + 1)..]);
            var owners = FindClasses(className, byName);
            var members = FindTest(owners, method, byName);
            if (members.Count > 0)
            {
                seen.UnionWith(members);
                found++;
                continue;
            }

            var project = NameOfProject(assembly);
            var own = owners.Concat(classes).FirstOrDefault(x =>
                          NameOfProject(x.ProjectPath).Equals(project, StringComparison.OrdinalIgnoreCase)) ??
                      owners.FirstOrDefault();
            var known = owners.SelectMany(x => x.Methods).FirstOrDefault(x => x.Name == method);
            if (known == null) classesWithUnmatched.Add(className);
            differences.Add(new TestDifference(
                RanNotFound,
                name,
                own?.ProjectPath ?? assembly,
                known?.MemberId,
                known != null
                    ? "The method is there, but no attribute of it was recognized as one of a test."
                    : (owners.Count > 0
                          ? "The class has no method of that name: it comes from a package or is written during the build, or the test has a name of its own."
                          : "The class isn't in the code that was analyzed. It may be written during the build, or be in another language.") +
                      NoteOnFrameworks(own)));
        }

        var projectsThatRan = classes
            .Where(x => x.Methods.Any(method => seen.Contains(method.MemberId)))
            .Select(x => x.ProjectPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        differences.AddRange(
            from type in classes
            from method in type.Methods
            where method.IsTest && !seen.Contains(method.MemberId)
            select new TestDifference(
                FoundNotRun,
                $"{NameOf(type)}.{method.Name}",
                type.ProjectPath,
                method.MemberId,
                WhyNotRun(type, projectsThatRan, classesWithUnmatched)));
        return new FoundTestComparison(methods.Count, found, differences);
    }

    private static string WhyNotRun(
        AnalyzedClass type, IReadOnlySet<string> projectsThatRan, IReadOnlySet<string> classesWithUnmatched)
    {
        if (type.IsAbstract) return "Its class is abstract, and no class that inherits from it gave a result for it.";
        if (!type.IsInTestProject) return "Its project isn't a test project.";
        if (classesWithUnmatched.Any(x => IsNameOf(x, type)))
            return "Its class has results that match no method, so this one may have run.";
        return projectsThatRan.Contains(type.ProjectPath)
            ? "Other tests of its project ran." + NoteOnFrameworks(type)
            : "No test of its project gave a result.";
    }

    private static string NoteOnFrameworks(AnalyzedClass? type)
    {
        return type is { Frameworks.Count: > 1 }
            ? " Or it is only there for some target frameworks: TestMap reads the code for one, and the project " +
              "lists several."
            : string.Empty;
    }

    /// <summary>A project's assembly has the name of its file, unless the project says otherwise.</summary>
    private static string NameOfProject(string path)
    {
        return Path.GetFileNameWithoutExtension(path.Replace('\\', '/'));
    }

    /// <summary>The test in one of the classes, else in the nearest base class that has it.</summary>
    private static IReadOnlyList<int> FindTest(
        IReadOnlyList<AnalyzedClass> owners, string method, ILookup<string, AnalyzedClass> byName)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        for (var level = owners; level.Count > 0;)
        {
            var tests = level.SelectMany(x => x.Methods).Where(x => x.IsTest && x.Name == method).ToList();
            if (tests.Count > 0) return tests.Select(x => x.MemberId).ToList();
            level = level.SelectMany(x => x.Bases).Where(visited.Add).SelectMany(x => byName[x]).ToList();
        }

        return [];
    }

    private static IReadOnlyList<AnalyzedClass> FindClasses(string fullName, ILookup<string, AnalyzedClass> byName)
    {
        return byName[fullName[(fullName.LastIndexOf('.') + 1)..]].Where(x => IsNameOf(fullName, x)).ToList();
    }

    /// <summary>The code analysis doesn't save the class around a nested one, so there may be more in between.</summary>
    private static bool IsNameOf(string fullName, AnalyzedClass type)
    {
        return fullName == NameOf(type) ||
               (fullName.EndsWith("." + type.Name, StringComparison.Ordinal) &&
                (type.Namespace.Length == 0 || fullName.StartsWith(type.Namespace + ".", StringComparison.Ordinal)));
    }

    private static string NameOf(AnalyzedClass type)
    {
        return type.Namespace.Length == 0 ? type.Name : $"{type.Namespace}.{type.Name}";
    }

    private static (string Assembly, string Name) Split(string text)
    {
        var space = text.IndexOf(".dll ", StringComparison.OrdinalIgnoreCase);
        return space < 0 ? (string.Empty, text.Trim()) : (text[..(space + 4)], text[(space + 5)..].Trim());
    }

    /// <summary>Takes out type arguments, such as <c>`1</c> and <c>&lt;Int32&gt;</c>, and writes nested classes with a dot.</summary>
    private static string Simplify(string fullName)
    {
        string before;
        do
        {
            before = fullName;
            fullName = TypeArguments().Replace(fullName, string.Empty);
        } while (fullName != before);

        return fullName.Replace('+', '.');
    }

    [GeneratedRegex(@"`\d+|<[^<>]*>|\[[^\[\]]*\]")]
    private static partial Regex TypeArguments();
}
