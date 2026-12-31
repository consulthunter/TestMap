using TestMap.Models.Code;
using TestMap.Services.ProjectDiscovery;

namespace TestMap.Rules;

/// <summary>
/// Which environment the tests of a repository run in. Every rule asks in the same order: the project's CI, then
/// the repository's files, then a default. Each answer says which of them it came from.
/// </summary>
public static class EnvironmentRules
{
    public const string OperatingSystemId = "operating-system";
    public const string SdkId = "sdk";
    public const string RuntimeId = "runtime";
    public const string TargetFrameworkId = "target-framework";
    public const string TestCommandId = "test-command";

    public const string Linux = "linux";
    public const string Windows = "windows";

    /// <summary>The newest version in the image, which TestMap doesn't look up.</summary>
    public const string NewestInImage = "newest in the image";

    /// <summary>The runtime that a test was built for, or the next newer in the image.</summary>
    public const string OwnRuntime = "the one of the framework";

    /// <summary>No framework is passed on, so <c>dotnet test</c> runs every one a project lists.</summary>
    public const string EveryFramework = "every framework";

    public static RepositoryEnvironment Decide(EnvironmentInput input)
    {
        var ci = CiRules.Job(input);
        var framework = TargetFramework(input, ci);
        var system = OperatingSystem(input, ci);
        var configuration = ci.Configuration.Length > 0 ? ci.Configuration : null;
        var sdk = Sdk(input, ci);
        var isOwnImage = input.RepositoryImage != null && system.Value != Windows;
        var dotnet = isOwnImage ? ImageRules.DotNet(input, sdk) : null;
        var choices = PlanRules.Decide(input, ci);
        var image = ImageRules.Image(input, dotnet, configuration, choices.Tests);
        return new RepositoryEnvironment
        {
            Answers =
            [
                ci.Answer,
                CiRules.TestProjects(input, ci),
                system,
                sdk,
                Runtime(isOwnImage),
                framework,
                TestCommand(choices.Tests, ci, framework),
                .. choices.Answers,
                image,
                ImageRules.DotNetAnswer(dotnet)
            ],
            Choices = choices,
            ImageDotNet = dotnet,
            Configuration = configuration,
            Filter = ci.Filter.Length > 0 ? ci.Filter : null,
            NotRunByCi = ci.LeftOut
        };
    }

    [Rule(RuleGroup.Environment, 3, OperatingSystemId, "Linux or Windows?",
        Steps =
        [
            "**CI:** Linux, when the job runs on Linux. Windows, when it runs on Windows and a project needs it, as " +
            "in the next step.",
            "**Project files:** Windows, when a project in the solutions sets `UseWPF` or `UseWindowsForms`, " +
            "targets the Windows platform, a `-windows` framework or the old .NET Framework (`net48` and " +
            "similar), has a `win…` runtime identifier, or references a package with `windowsdesktop` or " +
            "`microsoft.windows` in its name.",
            "**Default:** Linux."
        ],
        Notes =
        [
            "One such project is enough, also when it isn't a test project.",
            "A framework that a project lists only on Windows doesn't count, as long as it lists others.",
            "When the CI tests only on Windows or macOS and no project needs Windows, TestMap takes Linux and the " +
            "reason names the job. It doesn't try Windows afterwards.",
            "In a repository's own image, the later runs for one method follow this answer too. In the shared image it " +
            "decides only for the baseline run of the whole repository, and the later runs use the Docker context of the " +
            "config (`DefaultContext`), whatever this rule says."
        ],
        Recorded = "`environment_records`")]
    public static EnvironmentAnswer OperatingSystem(EnvironmentInput input, CiChoice ci)
    {
        if (ci.Job is { System: Linux } job)
            return FromCi(OperatingSystemId, Linux, job.SystemPlace, "The job runs on Linux.");

        var needing = input.Projects
            .Where(x => x.BuildMetadata.WindowsRequirement is WindowsRequirementType.Required
                or WindowsRequirementType.LikelyRequired)
            .OrderBy(x => x.BuildMetadata.WindowsRequirement != WindowsRequirementType.Required)
            .ToList();
        if (needing.Count == 0)
            return Default(OperatingSystemId, Linux, "No project in the solutions needs Windows." + ci.Job switch
            {
                null => string.Empty,
                { System: "" } => $" The system of the CI job can't be told ({ci.Job.SystemPlace}).",
                _ => $" The CI tests only on {(ci.Job.System == Windows ? "Windows" : "macOS")} " +
                     $"({ci.Job.SystemPlace}), so this is a try."
            });

        var first = needing[0];
        var reason = string.IsNullOrEmpty(first.BuildMetadata.WindowsRequirementReason)
            ? "needs Windows"
            : first.BuildMetadata.WindowsRequirementReason;
        if (ci.Job is { System: Windows })
            return FromCi(OperatingSystemId, Windows, ci.Job.SystemPlace,
                $"The job runs on Windows, and {Path.GetFileName(first.FilePath)} {reason}.");

        return FromProject(
            OperatingSystemId,
            Windows,
            input,
            first,
            first.BuildMetadata.WindowsRequirementLine,
            needing.Count == 1
                ? $"The project {reason}."
                : $"The project {reason}. {needing.Count} projects need Windows in all.");
    }

    [Rule(RuleGroup.Environment, 4, SdkId, "Which .NET SDK builds the repository?",
        Steps =
        [
            "**CI:** the version that `actions/setup-dotnet` installs before the tests. Of several, the newest, " +
            "unless the `global.json` at the top names a version: that then picks among them.",
            "**`global.json`** at the top of the repository, when it names an SDK version. `dotnet` then picks " +
            "an installed SDK by the `rollForward` in the same file, and fails when none fits.",
            "**Default:** the newest SDK in the image."
        ],
        Notes =
        [
            "A repository's own image is built from this answer. The rule `image-dotnet` says how.",
            "**The shared image doesn't use it.** There, `dotnet` picks by the `global.json` or takes the newest, " +
            "whatever the CI installs. [SETUP.md](../SETUP.md) lists its SDKs.",
            "A GitHub runner also has SDKs of its own, and `dotnet` takes the newest of all when no `global.json` " +
            "picks. So a job can have built with a newer SDK than the one it installs.",
            "A `global.json` in a deeper folder isn't used, because the build and the tests start at the top. " +
            "The mutation run for one method starts in a project's folder, where the nearest one counts. In the shared " +
            "image, so does the build that checks a generated test."
        ],
        Recorded = "`environment_records`")]
    public static EnvironmentAnswer Sdk(EnvironmentInput input, CiChoice ci)
    {
        var path = Path.Combine(input.RepositoryDirectory, GlobalJsonSdk.FileName);
        var sdk = GlobalJsonSdk.Read(path);
        var installed = ci.Job?.Sdks ?? [];
        if (installed.Count == 1 || (installed.Count > 1 && sdk.Version.Length == 0))
            return FromCi(
                SdkId,
                CiRules.NewestSdk(installed),
                ci.Job!.SdkPlace!,
                (installed.Count == 1
                    ? "The job installs this version."
                    : $"The newest that the job installs, of {string.Join(", ", installed)}.") +
                (sdk.Version.Length > 0
                    ? $" The global.json asks for {sdk.Version}, and picks in the image."
                    : input.RepositoryImage == null
                        ? " The shared image still uses its newest."
                        : string.Empty));

        var note = ci.Job switch
        {
            null => string.Empty,
            { SdkProblem.Length: > 0 } => $" The CI job doesn't help: {ci.Job.SdkProblem}.",
            { Sdks.Count: > 1 } => $" The CI job installs {string.Join(", ", installed)} ({ci.Job.SdkPlace}).",
            _ => " The CI job names no version."
        };
        if (sdk.Version.Length > 0)
            return new EnvironmentAnswer(
                SdkId,
                sdk.Version,
                EnvironmentSources.GlobalJson,
                GlobalJsonSdk.FileName,
                sdk.Line,
                sdk.RollForward.Length > 0
                    ? $"global.json asks for this version, with rollForward {sdk.RollForward}.{note}"
                    : $"global.json asks for this version and sets no rollForward.{note}");

        return Default(
            SdkId,
            NewestInImage,
            (File.Exists(path)
                ? "The global.json at the top of the repository names no SDK version."
                : "The repository has no global.json at its top.") + note);
    }

    [Rule(RuleGroup.Environment, 5, RuntimeId, "Which .NET runtime do the tests run on?",
        Steps =
        [
            "**A repository's own image:** the one of their framework. When that isn't in the image, the next newer " +
            "that is. The image sets `DOTNET_ROLL_FORWARD=Major`.",
            "**The shared image:** the newest in the image, because it sets `DOTNET_ROLL_FORWARD=latestMajor`."
        ],
        Notes =
        [
            "So in the shared image a test built for .NET 8 runs on the newest .NET, although .NET 8 is installed " +
            "too. .NET applies this setting also when the version a program asks for is there " +
            "([Microsoft](https://learn.microsoft.com/en-us/dotnet/core/versions/selection)).",
            "Tests for the old .NET Framework run on Windows and aren't affected.",
            "A CI runs them on the runtime of their framework, as a repository's own image does."
        ],
        Recorded = "`environment_records`")]
    public static EnvironmentAnswer Runtime(bool isOwnImage)
    {
        return isOwnImage
            ? Default(RuntimeId, OwnRuntime, "The image sets DOTNET_ROLL_FORWARD=Major.")
            : Default(RuntimeId, NewestInImage, "The images set DOTNET_ROLL_FORWARD=latestMajor.");
    }

    [Rule(RuleGroup.Environment, 6, TargetFrameworkId, "Which target framework do the tests run as?",
        Steps =
        [
            "**CI:** the framework that the job gives to `dotnet test`, when every test project lists it. Of several, " +
            "the newest that they all list.",
            "**Project files:** the newest framework that every test project lists. .NET 5 and later come " +
            "before .NET Core and .NET Standard, and the old .NET Framework comes last.",
            "**Default:** when the test projects share no framework, `dotnet test` gets none and runs every " +
            "framework that a project lists."
        ],
        Notes =
        [
            "Which ones a project lists is what MSBuild says about the finished project, after `Directory.Build.props` and " +
            "all other imported files, for Linux: a project can list more for Windows alone. Only a project that has none on " +
            "Linux gets those for Windows. When MSBuild can't read a project, its file alone counts.",
            "A condition with `IsOSPlatform` asks the machine that TestMap runs on, not the container. So on a Windows machine " +
            "such a project can still have frameworks that are only for Windows.",
            "This decides for everything that is measured in the whole repository: its tests, their coverage and mutation " +
            "testing. [project-framework](#project-framework) says what follows for each project."
        ],
        Recorded = "`environment_records`")]
    public static EnvironmentAnswer TargetFramework(EnvironmentInput input, CiChoice ci)
    {
        var testProjects = input.Projects.Where(x => x.BuildMetadata.IsTestProject).ToList();
        var note = string.Empty;
        if (ci.Framework.Length > 0)
        {
            if (testProjects.All(x => FrameworksOf(x).Contains(ci.Framework, StringComparer.OrdinalIgnoreCase)))
                return FromCi(TargetFrameworkId, ci.Framework, ci.Command!.Place, "The job tests this framework.");
            note = $" The CI job tests {ci.Framework}, which not every test project lists ({ci.Command!.Place}).";
        }

        if (testProjects.Count == 0)
            return Default(TargetFrameworkId, EveryFramework, "No test project was found.");

        var shared = testProjects
            .Select(FrameworksOf)
            .Aggregate((all, next) => all.Intersect(next, StringComparer.OrdinalIgnoreCase).ToList());
        var newest = TargetFrameworks.Newest(shared);
        if (string.IsNullOrWhiteSpace(newest))
            return Default(TargetFrameworkId, EveryFramework, "The test projects share no target framework." + note);

        return FromProject(
            TargetFrameworkId,
            newest,
            input,
            testProjects[0],
            testProjects[0].BuildMetadata.BuildTargetsLine,
            (testProjects.Count == 1
                ? "The newest framework that the test project lists."
                : $"The newest framework that all {testProjects.Count} test projects list.") + note);
    }

    [Rule(RuleGroup.Environment, 14, "project-framework", "For which target framework is a project's code read?",
        Steps =
        [
            "The one that the tests run as, by [target-framework](#target-framework), when the project lists it.",
            "Otherwise the one that MSBuild builds for tests of that framework: the newest of the same family that isn't " +
            "newer, then .NET Core, then .NET Standard.",
            "Otherwise the newest that the project lists. That is so when the test projects share no framework."
        ],
        Notes =
        [
            "Code after a condition such as `#if NET8_0_OR_GREATER` is there for some frameworks only. So everything that has " +
            "to do with a project uses this one: its methods, tests, metrics and smells, and the links between them.",
            "**The runs for one method**, which are its own baseline and every attempt, test and mutate with this framework of " +
            "the test project. So they build the code that the method was chosen from.",
            "A library that another one uses in another framework, such as one for .NET Standard, is read in that one as well, but " +
            "only to follow calls through it."
        ],
        Recorded = "`csharp_projects.default_build_target`, and all that the project lists in `build_targets`")]
    public static string ProjectFramework(CSharpProjectModel project, string? testFramework)
    {
        var listed = FrameworksOf(project);
        return (string.IsNullOrEmpty(testFramework) || testFramework == EveryFramework
                   ? null
                   : TargetFrameworks.Nearest(testFramework, listed)) ??
               TargetFrameworks.Newest(listed) ??
               string.Empty;
    }

    [Rule(RuleGroup.Environment, 7, TestCommandId, "Which command runs the tests?",
        Steps =
        [
            "**CI:** `dotnet test <solution or project> --framework <framework>` with the `--configuration` and the " +
            "`--filter` of the job, once for each solution or project in [what-to-test](#what-to-test). The build before it " +
            "gets the configuration too.",
            "**Default:** the same without a configuration or a filter."
        ],
        Notes =
        [
            "Only those values are taken from the CI. Each is checked and passed on by itself, never as the text " +
            "of the command. Test projects that the job leaves out run with its settings too.",
            "Mutation testing and the runs for one method use neither the configuration nor the filter. So their " +
            "coverage is that of a Debug build, also when the CI tests Release.",
            "TestMap adds a coverage collector, chosen by [coverage-tool](#coverage-tool), and the options that write " +
            "result files.",
            "A run for one method uses `dotnet test <test project>`.",
            "`dotnet test` can run nothing and still end well. So a solution or project that leaves no result file in any " +
            "try makes the run a failure (`tests_not_run`), and what the others gave is kept. One project of a solution that " +
            "ran nothing isn't noticed here; [found-tests](#found-tests) then counts its tests as having no result."
        ],
        Recorded = "`environment_records`")]
    public static EnvironmentAnswer TestCommand(
        IReadOnlyList<TestTarget> targets,
        CiChoice ci,
        EnvironmentAnswer targetFramework)
    {
        var arguments = targetFramework.Value == EveryFramework ? string.Empty : $" --framework {targetFramework.Value}";
        if (ci.Configuration.Length > 0) arguments += $" --configuration {ci.Configuration}";
        if (ci.Filter.Length > 0) arguments += $" --filter \"{ci.Filter}\"";

        var command = string.Join("; ", targets.Select(target => $"dotnet test {target.Path}{arguments}"));
        return ci.Job == null
            ? Default(TestCommandId, command, "TestMap's own command for every repository.")
            : FromCi(TestCommandId, command, ci.Command!.Place, "The job's settings, for what TestMap tests.");
    }

    private static EnvironmentAnswer FromCi(string question, string value, CiPlace place, string reason)
    {
        return new EnvironmentAnswer(question, value, EnvironmentSources.Ci, place.File, place.Line, reason);
    }

    private static EnvironmentAnswer Default(string question, string value, string reason)
    {
        return new EnvironmentAnswer(question, value, EnvironmentSources.Default, string.Empty, null, reason);
    }

    private static EnvironmentAnswer FromProject(
        string question,
        string value,
        EnvironmentInput input,
        CSharpProjectModel project,
        int? line,
        string reason)
    {
        return new EnvironmentAnswer(
            question,
            value,
            EnvironmentSources.ProjectFile,
            Path.GetRelativePath(input.RepositoryDirectory, project.FilePath).Replace('\\', '/'),
            line,
            reason);
    }

    internal static List<string> FrameworksOf(CSharpProjectModel project)
    {
        return (project.BuildMetadata.BuildTargets.Count > 0
                ? project.BuildMetadata.BuildTargets
                : project.BuildTargets)
            .Where(framework => !string.IsNullOrWhiteSpace(framework))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
