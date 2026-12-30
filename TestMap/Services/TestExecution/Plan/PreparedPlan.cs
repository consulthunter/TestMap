using TestMap.Models.Code;
using TestMap.Models.Configuration.Runtime;
using TestMap.Rules;

namespace TestMap.Services.TestExecution.Plan;

/// <summary>A test run in the plan, and the one with the other coverage tool that can follow it.</summary>
/// <param name="Path">What it tests, from the top of the repository.</param>
public sealed record PlannedTest(
    string Name, string Path, CoverageCollectorType Tool, string OtherName, CoverageCollectorType OtherTool);

/// <summary>A run of Stryker in the plan.</summary>
/// <param name="Report">The folder of its report, in <c>mutation/</c>.</param>
public sealed record PlannedMutation(string Name, string Report, MutationTarget Target);

/// <summary>A plan, and what its commands stand for.</summary>
/// <param name="RunId">In the names of the files that TestMap reads afterwards.</param>
/// <param name="Framework">The one that every test run and every run of Stryker gets, or null.</param>
public sealed record PreparedPlan(
    string RunId,
    string? Framework,
    RunPlan Plan,
    IReadOnlyList<PlannedTest> Tests,
    IReadOnlyList<PlannedMutation> Mutations);

/// <summary>
/// Turns the choices into commands. Each command is a list of words that no shell ever sees, and every path in it is
/// absolute, so nothing that a repository calls its files can be read as an option.
/// </summary>
public static class PlanWriter
{
    public const string CoverageFolder = "coverage";
    public const string MutationFolder = "mutation";

    /// <summary>
    /// The test projects in a file, then the lines that weren't run. Microsoft's tool has the test project itself in the
    /// file, so its place never changes. Coverlet leaves it out.
    /// </summary>
    private static readonly string[] CoverageOrder =
        ["<package [^>]*?\\bname=\"([^\"]*)\"", "<line number=\"(\\d+)\" hits=\"0\""];

    /// <summary>
    /// Otherwise the SDK puts the files of all test projects into one, in the order in which they ended, and only that one and
    /// a copy of each stay. The copies are named by the second and can overwrite each other.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> KeepsEachCoverageFile =
        new Dictionary<string, string> { ["VSTEST_DISABLE_ARTIFACTS_POSTPROCESSING"] = "1" };

    /// <summary>The whole repository: build, tests, coverage and mutation testing.</summary>
    /// <param name="root">The top of the repository in the container, which also tells its system.</param>
    public static PreparedPlan ForRepository(
        string runId, string root, RepositoryEnvironment environment, StepLimitConfig limits, int strykerConcurrency)
    {
        var configuration = Optional("--configuration", environment.Configuration);
        List<string> testOptions = [.. configuration, .. Optional("--filter", environment.Filter)];
        var builds = environment.Choices.Tests
            .Select((x, i) => Build($"{PlanSteps.Build}-{i + 1}", root, x.Path, configuration, limits))
            .ToList();
        var tests = environment.Choices.Tests
            .SelectMany(x => ByTool(x, environment.Choices.Tools))
            .Select((x, i) => Planned(i + 1, x.Path, x.Tool))
            .ToList();
        return Write(
            runId, root, environment.TargetFramework, testOptions, builds, tests, environment.Choices.Mutations, limits,
            strykerConcurrency);
    }

    /// <summary>The tests of one test project, and the mutants of the one source project they are about.</summary>
    /// <param name="mutation">Null when nothing is mutated.</param>
    public static PreparedPlan ForMethod(
        string runId, string root, string testProject, string? framework, CoverageCollectorType tool,
        MutationTarget? mutation, StepLimitConfig limits, int strykerConcurrency)
    {
        return Write(
            runId, root, framework, [], [], [Planned(1, testProject, tool)], mutation == null ? [] : [mutation], limits,
            strykerConcurrency);
    }

    /// <summary>Only a build of one project, to see whether a generated test compiles.</summary>
    /// <param name="folder">Where it starts, from the top of the repository. The nearest <c>global.json</c> counts.</param>
    public static PreparedPlan ForBuild(string runId, string root, string project, string folder, StepLimitConfig limits)
    {
        var steps = new Dictionary<string, IReadOnlyList<PlanCommand>>
        {
            [PlanSteps.Build] = [Build($"{PlanSteps.Build}-1", root, project, [], limits) with { Folder = folder }]
        };
        return new PreparedPlan(runId, null, new RunPlan(root, steps), [], []);
    }

    private static PreparedPlan Write(
        string runId,
        string root,
        string? framework,
        IReadOnlyList<string> testOptions,
        IReadOnlyList<PlanCommand> builds,
        IReadOnlyList<PlannedTest> tests,
        IReadOnlyList<MutationTarget> mutationTargets,
        StepLimitConfig limits,
        int strykerConcurrency)
    {
        List<string> options = [.. Optional("--framework", framework), .. testOptions];
        var mutations = new List<PlannedMutation>();
        foreach (var target in mutationTargets)
        {
            // Two projects in different folders can have the same name.
            var name = $"{System.IO.Path.GetFileNameWithoutExtension(target.Path)}_{runId}";
            var report = name;
            for (var i = 2; mutations.Any(x => x.Report.Equals(report, StringComparison.OrdinalIgnoreCase)); i++)
                report = $"{name}_{i}";
            mutations.Add(new PlannedMutation($"{PlanSteps.Mutation}-{mutations.Count + 1}", report, target));
        }

        var steps = new Dictionary<string, IReadOnlyList<PlanCommand>>();
        if (builds.Count > 0) steps[PlanSteps.Build] = builds;
        steps[PlanSteps.Tests] = tests.Select(x => Test(x.Name, root, x.Path, x.Tool, framework, options, limits)).ToList();
        steps[PlanSteps.TestsOther] =
            tests.Select(x => Test(x.OtherName, root, x.Path, x.OtherTool, framework, options, limits)).ToList();
        steps[PlanSteps.Merge] = Merge(runId, root, limits);
        if (mutations.Count > 0)
            steps[PlanSteps.Mutation] =
                mutations.Select(x => Mutate(x, root, framework, limits, strykerConcurrency)).ToList();
        return new PreparedPlan(runId, framework, new RunPlan(root, steps), tests, mutations);
    }

    private static PlannedTest Planned(int number, string path, CoverageCollectorType tool)
    {
        return new PlannedTest(
            $"{PlanSteps.Tests}-{number}", path, tool, $"{PlanSteps.TestsOther}-{number}", PlanRules.OtherTool(tool));
    }

    /// <summary>One <c>dotnet test</c> has one collector, so a solution is only tested as a whole when all projects share it.</summary>
    private static IEnumerable<(string Path, CoverageCollectorType Tool)> ByTool(
        TestTarget target, IReadOnlyDictionary<string, CoverageCollectorType> tools)
    {
        return target.TestProjects.Select(x => tools[x]).Distinct().Count() == 1
            ? [(target.Path, tools[target.TestProjects[0]])]
            : target.TestProjects.Select(x => (x, tools[x]));
    }

    private static PlanCommand Build(
        string name, string root, string path, IReadOnlyList<string> options, StepLimitConfig limits)
    {
        return new PlanCommand(
            name, ["dotnet", "build", Full(root, path), "--nologo", .. Words(options)], ".",
            PlanRules.MinutesFor(PlanSteps.Build, limits), []);
    }

    private static PlanCommand Test(
        string name, string root, string path, CoverageCollectorType tool, string? framework,
        IReadOnlyList<string> options, StepLimitConfig limits)
    {
        var collector = PlanRules.Collector(tool);
        var prefix = $"{System.IO.Path.GetFileNameWithoutExtension(path)}_{framework ?? "default"}_" +
                     string.Concat(collector.Select(x => char.IsLetterOrDigit(x) ? x : '_'));
        return new PlanCommand(
            name,
            [
                "dotnet", "test", Full(root, path), $"--collect:{collector}", "--logger", $"trx;LogFilePrefix={prefix}",
                "--results-directory", Full(root, CoverageFolder), .. Words(options)
            ],
            ".",
            PlanRules.MinutesFor(PlanSteps.Tests, limits),
            [$"{CoverageFolder}/*.trx", $"{CoverageFolder}/**/*.cobertura.xml"]) { Environment = KeepsEachCoverageFile };
    }

    /// <summary>
    /// Always the same two commands. The second makes one class out of two when the coverage tools write its path in different
    /// ways. Without its file, TestMap reads the first one's.
    /// </summary>
    private static IReadOnlyList<PlanCommand> Merge(string runId, string root, StepLimitConfig limits)
    {
        var merged = $"{CoverageFolder}/merged_{runId}_raw.cobertura.xml";
        var report = $"{CoverageFolder}/report_{runId}";
        var minutes = PlanRules.MinutesFor(PlanSteps.Merge, limits);
        return
        [
            new PlanCommand(
                $"{PlanSteps.Merge}-1",
                [
                    "dotnet-coverage", "merge", PlanArgument.EachFile($"{CoverageFolder}/**/*.cobertura.xml", CoverageOrder),
                    "--output", Full(root, merged), "--output-format", "cobertura"
                ],
                ".", minutes, [merged]),
            new PlanCommand(
                $"{PlanSteps.Merge}-2",
                [
                    "reportgenerator", $"-reports:{Full(root, merged)}", $"-targetdir:{Full(root, report)}",
                    "-reporttypes:Cobertura", "-verbosity:Verbose"
                ],
                ".", minutes, [$"{report}/Cobertura.xml"])
        ];
    }

    private static PlanCommand Mutate(
        PlannedMutation mutation, string root, string? framework, StepLimitConfig limits, int concurrency)
    {
        var target = mutation.Target;
        List<string> what = target.Solution != null
            ? ["--solution", Full(root, target.Solution)]
            : [.. target.TestProjects.SelectMany(x => new[] { "--test-project", Full(root, x) })];
        // Stryker takes the source project from the folder that it starts in.
        var folder = target.Solution != null || !target.SourceProject.Contains('/')
            ? "."
            : target.SourceProject[..target.SourceProject.LastIndexOf('/')];
        return new PlanCommand(
            mutation.Name,
            [
                "dotnet", "stryker", .. Words(what), .. Words(Optional("--target-framework", framework)),
                // Otherwise it stops at the first test that fails, and which others kill the mutant isn't known.
                "--disable-bail",
                .. Words(concurrency > 0 ? ["--concurrency", concurrency.ToString()] : []),
                "-r", "html", "-r", "markdown", "-r", "json", "--output", Full(root, $"{MutationFolder}/{mutation.Report}")
            ],
            folder,
            PlanRules.MinutesFor(PlanSteps.Mutation, limits),
            [$"{MutationFolder}/{mutation.Report}/reports/mutation-report.json"]);
    }

    private static string Full(string root, string path)
    {
        return root.Contains('\\') ? $@"{root}\{path.Replace('/', '\\')}" : $"{root}/{path}";
    }

    private static IReadOnlyList<string> Optional(string option, string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? [] : [option, value];
    }

    private static IEnumerable<PlanArgument> Words(IEnumerable<string> words)
    {
        return words.Select(x => (PlanArgument)x);
    }
}
