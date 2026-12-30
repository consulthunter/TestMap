using TestMap.Models.Code;
using TestMap.Models.Configuration.Runtime;
using TestMap.Services.TestExecution.Plan;

namespace TestMap.Rules;

/// <summary>One solution or project whose tests run.</summary>
/// <param name="Path">From the top of the repository.</param>
/// <param name="TestProjects">The test projects that only this one runs. A solution can hold no other.</param>
public sealed record TestTarget(string Path, IReadOnlyList<string> TestProjects);

/// <summary>One run of Stryker.</summary>
/// <param name="Solution">The solution that it goes through, or null for one source project.</param>
/// <param name="SourceProject">The source project that it changes, or empty for a whole solution.</param>
/// <param name="TestProjects">The test projects that try to notice. Empty for a whole solution, which knows them.</param>
public sealed record MutationTarget(string? Solution, string SourceProject, IReadOnlyList<string> TestProjects)
{
    public string Path => Solution ?? SourceProject;
}

/// <summary>What a repository's tests, coverage and mutation testing run on, with an answer for each choice.</summary>
/// <param name="Tools">The coverage tool of each test project, by its path.</param>
public sealed record PlanChoices(
    IReadOnlyList<TestTarget> Tests,
    IReadOnlyDictionary<string, CoverageCollectorType> Tools,
    IReadOnlyList<MutationTarget> Mutations,
    IReadOnlyList<EnvironmentAnswer> Answers);

/// <summary>What is tested, with which coverage tool, and what is mutated. The script in the container only runs it.</summary>
public static class PlanRules
{
    public const string TestTargetsId = "what-to-test";
    public const string CoverageToolId = "coverage-tool";
    public const string MutationTargetsId = "what-to-mutate";
    public const string MutationSourceId = "what-to-mutate-for-a-method";
    public const string TimeLimitId = "time-limit";

    public const string Nothing = "nothing";

    private static readonly StringComparer ByPath = StringComparer.OrdinalIgnoreCase;

    public static PlanChoices Decide(EnvironmentInput input, CiChoice ci)
    {
        var (tests, testAnswer) = TestTargets(input, ci);
        var (tools, toolAnswer) = CoverageTools(input, ci);
        var (mutations, mutationAnswer) = MutationTargets(input, tests);
        return new PlanChoices(tests, tools, mutations, [testAnswer, toolAnswer, mutationAnswer]);
    }

    [Rule(RuleGroup.Environment, 8, TestTargetsId, "What is built and tested?",
        Steps =
        [
            "**One solution that holds every test project:** that solution. Of several, the one that the CI job tests, then " +
            "the one with the most projects, then the one nearest to the top of the repository.",
            "**CI:** when no solution holds them all, the solutions and projects that the job tests, in its order.",
            "**What the CI leaves out, or without a job:** the solutions with the most test projects first, and then each " +
            "test project that is left by itself."
        ],
        Notes =
        [
            "Every test project runs **once**. A solution that would run one of them a second time isn't taken, and its " +
            "other test projects run by themselves.",
            "A repository's own image is built from the same list. So a solution without tests, such as one with samples, isn't " +
            "built, and can't make the repository fail.",
            "Which projects are test projects is the rule [test-projects](#test-projects).",
            "TestMap finds projects through solutions. A test project that is in none isn't known, and doesn't run."
        ],
        Recorded = "`environment_records`")]
    public static (IReadOnlyList<TestTarget> Targets, EnvironmentAnswer Answer) TestTargets(
        EnvironmentInput input, CiChoice ci)
    {
        var tests = TestProjectsOf(input);
        if (tests.Count == 0)
            return ([], Default(TestTargetsId, Nothing, "No test project was found."));

        var commands = ci.Job?.Commands.Where(x => x.Problem.Length == 0).ToList() ?? [];
        var inCi = commands.Select(x => x.Target).ToHashSet(ByPath);
        if (SolutionWith(input, tests, inCi) is { } whole)
        {
            var command = commands.FirstOrDefault(x => ByPath.Equals(x.Target, whole));
            var reason = tests.Count == 1
                ? "The solution holds the test project."
                : $"One solution holds all {tests.Count} test projects.";
            return ([new TestTarget(whole, tests)], command == null
                ? FromFile(TestTargetsId, whole, whole, null, reason)
                : new EnvironmentAnswer(
                    TestTargetsId, whole, EnvironmentSources.Ci, command.Place.File, command.Place.Line,
                    reason + " The job tests it."));
        }

        var targets = new List<TestTarget>();
        var left = new HashSet<string>(tests, ByPath);
        void Take(string path, IReadOnlyCollection<string> projects)
        {
            var its = tests.Where(x => projects.Contains(x, ByPath)).ToList();
            if (its.Count == 0) return;
            if (its.All(left.Contains))
            {
                targets.Add(new TestTarget(path, its));
                left.ExceptWith(its);
                return;
            }

            foreach (var project in its.Where(left.Remove).ToList()) targets.Add(new TestTarget(project, [project]));
        }

        // A solution that TestMap couldn't load can't be mapped to projects, so its own list of them counts.
        foreach (var command in commands) Take(command.Target, command.Projects);
        var byCi = targets.Count;
        foreach (var solution in input.Solutions
                     .Select(x => (Path: x, Tests: tests.Where(ProjectsIn(input, x).Contains).ToList()))
                     .Where(x => x.Tests.Count > 1 && x.Tests.All(left.Contains))
                     .OrderByDescending(x => x.Tests.Count)
                     .ThenBy(x => x.Path, StringComparer.Ordinal)
                     .ToList())
            if (solution.Tests.All(left.Contains)) Take(solution.Path, solution.Tests);
        foreach (var project in tests.Where(left.Contains).ToList()) Take(project, [project]);

        var value = string.Join("; ", targets.Select(x => x.Path));
        var why = $"No solution holds all {tests.Count} test projects.";
        if (byCi == 0)
            return (targets, FromFile(
                TestTargetsId, value, targets[0].Path, null, why + " Each of them runs once this way."));
        return (targets, new EnvironmentAnswer(
            TestTargetsId, value, EnvironmentSources.Ci, commands[0].Place.File, commands[0].Place.Line,
            why + (byCi == targets.Count
                ? " The job tests these."
                : $" The job tests the first {byCi}, and the rest is what it leaves out.")));
    }

    [Rule(RuleGroup.Environment, 9, CoverageToolId, "Which tool collects the coverage?",
        Steps =
        [
            "**CI:** Microsoft's, when the job runs the test project with `--collect \"Code Coverage\"` or under " +
            "`dotnet-coverage`.",
            "**Packages:** `XPlat Code Coverage`, which is coverlet, when the test project has `coverlet.collector`. MSBuild " +
            "says so, so the package can also come from a `Directory.Build.props` or another file that the project imports.",
            "**Default:** `Code Coverage;Format=Cobertura`, which is Microsoft's. `Microsoft.NET.Test.Sdk` brings it along."
        ],
        Notes =
        [
            "A CI that asks for `XPlat Code Coverage` changes nothing by itself: without the package, that tool finds nothing.",
            "Test projects with different tools run separately, also when one solution holds them. Otherwise only some of " +
            "them would get coverage.",
            "**Every test project has a coverage file of its own**, also when one command tests a whole solution. By itself, the " +
            "SDK puts the files of Microsoft's tool into one, in the order in which the projects end. The number of branches " +
            "depends on that order, so TestMap merges the files itself, always in the same one.",
            "**The other tool** gets a turn only for a command that left no coverage file and wasn't ended by the time limit. " +
            "Its tests then run a second time, and both results are stored.",
            "The runs for one method use the tool of their test project, so their coverage compares with the baseline's.",
            "`coverlet.msbuild`, which a CI switches on with `/p:CollectCoverage=true`, isn't used."
        ],
        Recorded = "`environment_records`; `coverage_reports.successful_collector`, and each try in `collection_metadata`")]
    public static (IReadOnlyDictionary<string, CoverageCollectorType> Tools, EnvironmentAnswer Answer) CoverageTools(
        EnvironmentInput input, CiChoice ci)
    {
        var tools = new Dictionary<string, CoverageCollectorType>(ByPath);
        EnvironmentAnswer? first = null;
        foreach (var project in input.Projects.Where(x => x.BuildMetadata.IsTestProject))
        {
            var (tool, answer) = CoverageTool(input, ci, project);
            tools[Relative(input, project.FilePath)] = tool;
            first ??= answer;
        }

        if (first == null) return (tools, Default(CoverageToolId, Nothing, "No test project was found."));
        var different = tools.GroupBy(x => x.Value, x => x.Key).ToList();
        return (tools, different.Count == 1
            ? first
            : first with
            {
                Value = string.Join("; ", different.Select(x => $"{Collector(x.Key)} for {string.Join(", ", x)}")),
                Reason = first.Reason + " The test projects use different tools, so each runs by itself."
            });
    }

    /// <summary>The tool of one test project. Also for one that TestMap only just made.</summary>
    public static (CoverageCollectorType Tool, EnvironmentAnswer Answer) CoverageTool(
        EnvironmentInput input, CiChoice ci, CSharpProjectModel project)
    {
        var path = Relative(input, project.FilePath);
        var command = ci.Job?.Commands.FirstOrDefault(x =>
            x.Problem.Length == 0 && x.Collector == CoverageCollectorType.MicrosoftCodeCoverage &&
            x.Projects.Contains(path, ByPath));
        if (command != null)
            return (CoverageCollectorType.MicrosoftCodeCoverage, new EnvironmentAnswer(
                CoverageToolId, Collector(CoverageCollectorType.MicrosoftCodeCoverage), EnvironmentSources.Ci,
                command.Place.File, command.Place.Line, "The job collects coverage with it."));

        return project.BuildMetadata.CoverageCollector == CoverageCollectorType.Coverlet
            ? (CoverageCollectorType.Coverlet, FromFile(
                CoverageToolId, Collector(CoverageCollectorType.Coverlet), path, null, "The project has the package coverlet.collector."))
            : (CoverageCollectorType.MicrosoftCodeCoverage, Default(
                CoverageToolId, Collector(CoverageCollectorType.MicrosoftCodeCoverage),
                "The test project doesn't have the package coverlet.collector."));
    }

    [Rule(RuleGroup.Environment, 10, MutationTargetsId, "What is mutated in a baseline?",
        Steps =
        [
            "**One solution** that holds every test project and every source project that they reference: Stryker goes " +
            "through that solution once. It is chosen in the same way as in [what-to-test](#what-to-test).",
            "**Otherwise** each of those source projects once, together with all the test projects that reference it, also " +
            "through another project.",
            "**Nothing**, when the test projects reference no source project and no solution holds them."
        ],
        Notes =
        [
            "Stryker runs all tests that reach a mutant, also after one has failed (`--disable-bail`), so not only the first test " +
            "that kills it is known. That holds for baselines and attempts.",
            "Stryker builds the projects itself, as Debug, whatever the CI tests. It gets the framework that the tests run as " +
            "([target-framework](#target-framework)). Without one it picks a framework by itself, and so it does for a project " +
            "that doesn't list this one.",
            "**The score of the repository** counts the mutants of all runs together: detected ones by all that count. It isn't " +
            "the average of the runs, since a project with three mutants would then weigh as much as one with three hundred.",
            "Each run of Stryker leaves a report of its own in `mutation_testing_reports`."
        ],
        Recorded = "`environment_records`")]
    public static (IReadOnlyList<MutationTarget> Targets, EnvironmentAnswer Answer) MutationTargets(
        EnvironmentInput input, IReadOnlyList<TestTarget> testTargets)
    {
        var tests = TestProjectsOf(input);
        if (tests.Count == 0) return ([], Default(MutationTargetsId, Nothing, "No test project was found."));

        var testsOf = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var test in tests)
        foreach (var source in SourcesOf(input, test))
        {
            if (!testsOf.TryGetValue(source, out var its)) testsOf[source] = its = [];
            its.Add(test);
        }

        var tested = testTargets.Select(x => x.Path).ToHashSet(ByPath);
        if (SolutionWith(input, [.. tests, .. testsOf.Keys], tested) is { } whole)
            return ([new MutationTarget(whole, string.Empty, [])], FromFile(
                MutationTargetsId, whole, whole, null,
                "One solution holds the test projects and every source project that they reference."));
        if (testsOf.Count == 0)
            return ([], Default(MutationTargetsId, Nothing, "The test projects reference no source project."));

        return (
            testsOf.Select(x => new MutationTarget(null, x.Key, x.Value)).ToList(),
            FromFile(
                MutationTargetsId, string.Join("; ", testsOf.Keys), tests[0], null,
                "No solution holds the test projects and every source project that they reference, so each of those is " +
                "mutated by itself."));
    }

    [Rule(RuleGroup.Environment, 15, MutationSourceId, "What is mutated for one method?",
        Steps =
        [
            "The project that holds the method, with the one test project that the generated test is in.",
            "When that project's file isn't there, or is the test project itself, the run fails and says so. No other " +
            "project takes its place."
        ],
        Notes =
        [
            "The baseline of the method and every attempt mutate the same project, so their scores compare."
        ],
        Recorded = "`mutation_testing_reports.source_project_path`")]
    public static MutationTarget MutationSource(string sourceProject, bool isThere, string testProject)
    {
        if (!isThere)
            throw new InvalidOperationException(
                $"The project that holds the method isn't in the repository: {sourceProject}. Nothing else is mutated in its place.");
        if (ByPath.Equals(sourceProject, testProject))
            throw new InvalidOperationException(
                $"The method is in the test project itself, {testProject}, so there is no source project to mutate.");
        return new MutationTarget(null, sourceProject, [testProject]);
    }

    [Rule(RuleGroup.Environment, 16, TimeLimitId, "When is a command in a container ended?",
        Steps =
        [
            "A build, or merging the coverage: after `BuildMinutes`, 60 by default.",
            "A test run: after `TestMinutes`, 60 by default.",
            "A run of Stryker: after `MutationMinutes`, 720 by default."
        ],
        Notes =
        [
            "Everything that the command started ends with it. The next command of the step still runs.",
            "Stryker writes its report last. So a run that is ended has no score at all, and the log says that the time was up.",
            "Each command has a limit of its own, so a repository whose tests run in two commands can take twice as long.",
            "The limits are the settings under [`Docker.Limits`](../CONFIG.md#runtimeconfig). They aren't part of what an " +
            "experiment was measured with: a limit takes a result away, and never changes one."
        ],
        Recorded = "`steps/<run>/` in the output folder: the time and the exit code of every command")]
    public static int MinutesFor(string step, StepLimitConfig limits)
    {
        var minutes = step switch
        {
            PlanSteps.Tests or PlanSteps.TestsOther => limits.TestMinutes,
            PlanSteps.Mutation => limits.MutationMinutes,
            _ => limits.BuildMinutes
        };
        return minutes > 0
            ? minutes
            : throw new InvalidOperationException($"Docker.Limits has no time for the step {step}. It needs a minute at least.");
    }

    /// <summary>What <c>dotnet test --collect</c> calls the tool.</summary>
    public static string Collector(CoverageCollectorType tool)
    {
        return tool == CoverageCollectorType.Coverlet ? "XPlat Code Coverage" : "Code Coverage;Format=Cobertura";
    }

    public static CoverageCollectorType OtherTool(CoverageCollectorType tool)
    {
        return tool == CoverageCollectorType.Coverlet
            ? CoverageCollectorType.MicrosoftCodeCoverage
            : CoverageCollectorType.Coverlet;
    }

    private static string? SolutionWith(EnvironmentInput input, IReadOnlyCollection<string> projects, HashSet<string> preferred)
    {
        return input.Solutions
            .Where(x => projects.All(ProjectsIn(input, x).Contains))
            .OrderByDescending(preferred.Contains)
            .ThenByDescending(x => ProjectsIn(input, x).Count)
            .ThenBy(x => x.Count(y => y == '/'))
            .ThenBy(x => x, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    private static HashSet<string> ProjectsIn(EnvironmentInput input, string solution)
    {
        return (input.ProjectsIn.TryGetValue(solution, out var projects)
            ? projects
            : input.Projects.Select(x => Relative(input, x.FilePath))).ToHashSet(ByPath);
    }

    private static List<string> TestProjectsOf(EnvironmentInput input)
    {
        return input.Projects
            .Where(x => x.BuildMetadata.IsTestProject)
            .Select(x => Relative(input, x.FilePath))
            .Distinct(ByPath)
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Every project that a test project reaches and that holds no tests.</summary>
    private static HashSet<string> SourcesOf(EnvironmentInput input, string testProject)
    {
        var known = input.Projects.DistinctBy(x => Relative(input, x.FilePath), ByPath)
            .ToDictionary(x => Relative(input, x.FilePath), ByPath);
        var seen = new HashSet<string>(ByPath) { testProject };
        var open = new Queue<string>(seen);
        while (open.TryDequeue(out var path))
            foreach (var reference in known.GetValueOrDefault(path)?.ProjectReferences ?? [])
            {
                var next = Relative(input, reference);
                // A project outside the repository can't be in the container.
                if (!next.StartsWith("../", StringComparison.Ordinal) && seen.Add(next)) open.Enqueue(next);
            }

        return seen.Where(x => known.GetValueOrDefault(x)?.BuildMetadata.IsTestProject != true && !ByPath.Equals(x, testProject))
            .ToHashSet(ByPath);
    }

    private static string Relative(EnvironmentInput input, string path)
    {
        return Path.GetRelativePath(input.RepositoryDirectory, path).Replace('\\', '/');
    }

    private static EnvironmentAnswer FromFile(string question, string value, string file, int? line, string reason)
    {
        return new EnvironmentAnswer(question, value, EnvironmentSources.ProjectFile, file, line, reason);
    }

    private static EnvironmentAnswer Default(string question, string value, string reason)
    {
        return new EnvironmentAnswer(question, value, EnvironmentSources.Default, string.Empty, null, reason);
    }
}
