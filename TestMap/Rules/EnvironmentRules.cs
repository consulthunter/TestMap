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

    /// <summary>No framework is passed on, so <c>dotnet test</c> runs every one a project lists.</summary>
    public const string EveryFramework = "every framework";

    public static RepositoryEnvironment Decide(EnvironmentInput input)
    {
        var framework = TargetFramework(input);
        return new RepositoryEnvironment
        {
            Answers =
            [
                OperatingSystem(input),
                Sdk(input),
                Runtime(input),
                framework,
                TestCommand(input, framework)
            ]
        };
    }

    [Rule(RuleGroup.Environment, 2, OperatingSystemId, "Linux or Windows?",
        Steps =
        [
            "**CI**, once it is read.",
            "**Project files:** Windows, when a project in the solutions sets `UseWPF` or `UseWindowsForms`, " +
            "targets the Windows platform, a `-windows` framework or the old .NET Framework (`net48` and " +
            "similar), has a `win…` runtime identifier, or references a package with `windowsdesktop` or " +
            "`microsoft.windows` in its name.",
            "**Default:** Linux."
        ],
        Notes =
        [
            "One such project is enough, also when it isn't a test project.",
            "This decides for the baseline run of the whole repository. The later runs for one method use the " +
            "Docker context of the config (`DefaultContext`), whatever this rule says."
        ],
        Recorded = "`environment_records`")]
    public static EnvironmentAnswer OperatingSystem(EnvironmentInput input)
    {
        if (input.Ci.TryGetValue(OperatingSystemId, out var ci)) return ci;

        var needing = input.Projects
            .Where(x => x.BuildMetadata.WindowsRequirement is WindowsRequirementType.Required
                or WindowsRequirementType.LikelyRequired)
            .OrderBy(x => x.BuildMetadata.WindowsRequirement != WindowsRequirementType.Required)
            .ToList();
        if (needing.Count == 0)
            return Default(OperatingSystemId, Linux, "No project in the solutions needs Windows.");

        var first = needing[0];
        var reason = string.IsNullOrEmpty(first.BuildMetadata.WindowsRequirementReason)
            ? "needs Windows"
            : first.BuildMetadata.WindowsRequirementReason;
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

    [Rule(RuleGroup.Environment, 3, SdkId, "Which .NET SDK builds the repository?",
        Steps =
        [
            "**CI**, once it is read.",
            "**`global.json`** at the top of the repository, when it names an SDK version. `dotnet` then picks " +
            "an installed SDK by the `rollForward` in the same file, and fails when none fits.",
            "**Default:** the newest SDK in the image."
        ],
        Notes =
        [
            "TestMap passes no version on. This is how `dotnet` chooses, and the record says what it was given. " +
            "[SETUP.md](../SETUP.md) lists the SDKs in the images.",
            "A `global.json` in a deeper folder isn't used, because the build and the tests start at the top. " +
            "Two later steps start in a project's folder, where the nearest one counts: the build that checks a " +
            "generated test, and the mutation run for one method."
        ],
        Recorded = "`environment_records`")]
    public static EnvironmentAnswer Sdk(EnvironmentInput input)
    {
        if (input.Ci.TryGetValue(SdkId, out var ci)) return ci;

        var path = Path.Combine(input.RepositoryDirectory, GlobalJsonSdk.FileName);
        var sdk = GlobalJsonSdk.Read(path);
        if (sdk.Version.Length > 0)
            return new EnvironmentAnswer(
                SdkId,
                sdk.Version,
                EnvironmentSources.GlobalJson,
                GlobalJsonSdk.FileName,
                sdk.Line,
                sdk.RollForward.Length > 0
                    ? $"global.json asks for this version, with rollForward {sdk.RollForward}."
                    : "global.json asks for this version and sets no rollForward.");

        return Default(
            SdkId,
            NewestInImage,
            File.Exists(path)
                ? "The global.json at the top of the repository names no SDK version."
                : "The repository has no global.json at its top.");
    }

    [Rule(RuleGroup.Environment, 4, RuntimeId, "Which .NET runtime do the tests run on?",
        Steps =
        [
            "**CI**, once it is read.",
            "**Default:** the newest runtime in the image, because the images set " +
            "`DOTNET_ROLL_FORWARD=latestMajor`."
        ],
        Notes =
        [
            "So a test built for .NET 8 runs on the newest .NET, although .NET 8 is installed too. .NET applies " +
            "this setting also when the version a program asks for is there " +
            "([Microsoft](https://learn.microsoft.com/en-us/dotnet/core/versions/selection)).",
            "Tests for the old .NET Framework run on Windows and aren't affected."
        ],
        Recorded = "`environment_records`")]
    public static EnvironmentAnswer Runtime(EnvironmentInput input)
    {
        return input.Ci.TryGetValue(RuntimeId, out var ci)
            ? ci
            : Default(RuntimeId, NewestInImage, "The images set DOTNET_ROLL_FORWARD=latestMajor.");
    }

    [Rule(RuleGroup.Environment, 5, TargetFrameworkId, "Which target framework do the tests run as?",
        Steps =
        [
            "**CI**, once it is read.",
            "**Project files:** the newest framework that every test project lists. .NET 5 and later come " +
            "before .NET Core and .NET Standard, and the old .NET Framework comes last.",
            "**Default:** when the test projects share no framework, `dotnet test` gets none and runs every " +
            "framework that a project lists."
        ],
        Notes =
        [
            "This decides for the baseline run of the whole repository. The later runs for one method, which are " +
            "its own baseline and every attempt, use the **first** framework that its test project lists. That " +
            "can be another one.",
            "A framework set in `Directory.Build.props` isn't seen. A project without one of its own counts as " +
            "sharing none."
        ],
        Recorded = "`environment_records`")]
    public static EnvironmentAnswer TargetFramework(EnvironmentInput input)
    {
        if (input.Ci.TryGetValue(TargetFrameworkId, out var ci)) return ci;

        var testProjects = input.Projects.Where(x => x.BuildMetadata.IsTestProject).ToList();
        if (testProjects.Count == 0)
            return Default(TargetFrameworkId, EveryFramework, "No test project was found.");

        var shared = testProjects
            .Select(FrameworksOf)
            .Aggregate((all, next) => all.Intersect(next, StringComparer.OrdinalIgnoreCase).ToList());
        var newest = TargetFrameworks.Newest(shared);
        if (string.IsNullOrWhiteSpace(newest))
            return Default(TargetFrameworkId, EveryFramework, "The test projects share no target framework.");

        return FromProject(
            TargetFrameworkId,
            newest,
            input,
            testProjects[0],
            testProjects[0].BuildMetadata.BuildTargetsLine,
            testProjects.Count == 1
                ? "The newest framework that the test project lists."
                : $"The newest framework that all {testProjects.Count} test projects list.");
    }

    [Rule(RuleGroup.Environment, 6, TestCommandId, "Which command runs the tests?",
        Steps =
        [
            "**CI**, once it is read.",
            "**Default:** `dotnet test <solution> --framework <framework>`, once for each solution and without a " +
            "filter."
        ],
        Notes =
        [
            "TestMap adds a coverage collector, and the options that write result files. It tries " +
            "`XPlat Code Coverage` first and then `Code Coverage;Format=Cobertura`, and stops at the first that " +
            "gives a coverage file. So the tests can run twice.",
            "A run for one method uses `dotnet test <test project>`. Its first collector follows the project's " +
            "packages: `XPlat Code Coverage` with `coverlet.collector`, else `Code Coverage;Format=Cobertura`."
        ],
        Recorded = "`environment_records`")]
    public static EnvironmentAnswer TestCommand(EnvironmentInput input, EnvironmentAnswer targetFramework)
    {
        if (input.Ci.TryGetValue(TestCommandId, out var ci)) return ci;

        var framework = targetFramework.Value == EveryFramework ? string.Empty : $" --framework {targetFramework.Value}";
        return Default(
            TestCommandId,
            string.Join("; ", input.Solutions.Select(solution => $"dotnet test {solution}{framework}")),
            "TestMap's own command for every repository.");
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

    private static List<string> FrameworksOf(CSharpProjectModel project)
    {
        return (project.BuildMetadata.BuildTargets.Count > 0
                ? project.BuildMetadata.BuildTargets
                : project.BuildTargets)
            .Where(framework => !string.IsNullOrWhiteSpace(framework))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
