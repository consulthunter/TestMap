using System.Text.RegularExpressions;
using TestMap.Models.Code;
using TestMap.Services.ProjectDiscovery;

namespace TestMap.Rules;

/// <summary>What one project file says about how its project has to be built and tested.</summary>
internal static partial class ProjectRules
{
    /// <summary>Packages that write the tests from other files while the project builds.</summary>
    private static readonly string[] PackagesThatWriteTests = ["SpecFlow", "Reqnroll"];

    /// <param name="frameworks">The test frameworks that the project uses, by name.</param>
    /// <param name="exampleTest">One test of the project, in a class that can run. Null when it has none.</param>
    [Rule(RuleGroup.Tests, 2, "test-projects", "Which projects hold tests?",
        Steps =
        [
            "MSBuild sets `IsTestProject` to false for it, and it isn't an application that runs its own tests: no.",
            "It has a test, by the rule [test](#test), in a class that isn't abstract: yes.",
            "MSBuild sets `IsTestProject` to true and it uses SpecFlow or Reqnroll, which write the tests during the build: yes.",
            "Otherwise no. So a helper library that uses a test framework and holds no test isn't a test project."
        ],
        Notes =
        [
            "MSBuild's answers are those of the finished project, after `Directory.Build.props` and all other imported files. " +
            "For several target frameworks, it is asked about the newest. When MSBuild can't read a project, only the project " +
            "file counts, and `ProjectSourceReason` says so.",
            "MSBuild alone isn't enough: the package `xunit.core` calls every library that uses it a test project.",
            "No method of a project that uses a test framework is chosen for an experiment, whether it is a test project or not."
        ],
        Recorded = "`csharp_projects.build_metadata`: `IsTestProject`, `TestProjectReason`, `TestFrameworks` and `ProjectSource`")]
    public static TestProjectAnswer TestProject(
        FinishedProject project, IReadOnlyCollection<string> frameworks, string? exampleTest)
    {
        var isTestProject = project.GetProperty("IsTestProject");
        var runsItself = IsTrue(project.GetProperty("IsTestingPlatformApplication"));
        if (isTestProject.Equals("false", StringComparison.OrdinalIgnoreCase) && !runsItself)
            return new TestProjectAnswer(false, "The project sets IsTestProject to false.");

        if (exampleTest != null)
            return new TestProjectAnswer(
                true,
                IsTrue(isTestProject) || runsItself
                    ? $"It holds tests, such as {exampleTest}."
                    : $"It holds tests, such as {exampleTest}. Nothing sets IsTestProject, so dotnet test may leave it out.");

        if (IsTrue(isTestProject) && project.Packages.FirstOrDefault(package => PackagesThatWriteTests.Any(name =>
                package.StartsWith(name, StringComparison.OrdinalIgnoreCase))) is { } writer)
            return new TestProjectAnswer(true, $"{writer} writes its tests during the build.");

        return new TestProjectAnswer(
            false,
            frameworks.Count == 0
                ? "It uses no test framework and holds no test."
                : $"It uses {string.Join(" and ", frameworks)}, but holds no test that can run.");
    }

    private static bool IsTrue(string value)
    {
        return value.Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether one project needs Windows. <see cref="EnvironmentRules.OperatingSystem"/> decides for the whole
    /// solution from this, and its description covers both.
    /// </summary>
    public static WindowsNeed WindowsRequirement(
        ProjectFileAnalysis projectFile,
        IReadOnlyList<string> buildTargets,
        int? buildTargetsLine)
    {
        foreach (var name in new[] { "UseWPF", "UseWindowsForms" })
            if (projectFile.GetProperty(name).Equals("true", StringComparison.OrdinalIgnoreCase))
                return Required($"sets {name}", projectFile.GetPropertyLine(name));

        if (projectFile.GetProperty("TargetPlatformIdentifier").Equals("Windows", StringComparison.OrdinalIgnoreCase))
            return Required("targets the Windows platform", projectFile.GetPropertyLine("TargetPlatformIdentifier"));

        if (buildTargets.FirstOrDefault(x => x.Contains("-windows", StringComparison.OrdinalIgnoreCase)) is { } windows)
            return Required($"targets {windows}", buildTargetsLine);

        if (buildTargets.FirstOrDefault(x => OldNetFramework().IsMatch(x.Trim())) is { } old)
            return Required($"targets {old}, the old .NET Framework", buildTargetsLine);

        var identifier = projectFile.GetProperty("RuntimeIdentifier");
        if (IsWindowsIdentifier(identifier))
            return Likely($"has the runtime identifier {identifier}", projectFile.GetPropertyLine("RuntimeIdentifier"));

        if (SplitList(projectFile.GetProperty("RuntimeIdentifiers")).FirstOrDefault(IsWindowsIdentifier) is { } listed)
            return Likely($"lists the runtime identifier {listed}", projectFile.GetPropertyLine("RuntimeIdentifiers"));

        if (projectFile.PackageReferences.FirstOrDefault(x =>
                x.Value.Contains("windowsdesktop", StringComparison.OrdinalIgnoreCase) ||
                x.Value.Contains("microsoft.windows", StringComparison.OrdinalIgnoreCase)) is { } package)
            return Likely($"references {package.Value}", package.Line);

        return new WindowsNeed(
            buildTargets.Count == 0 ? WindowsRequirementType.Unknown : WindowsRequirementType.NotRequired,
            string.Empty,
            null);
    }

    public static List<string> SplitList(string value)
    {
        return value
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool IsWindowsIdentifier(string identifier)
    {
        return identifier.StartsWith("win", StringComparison.OrdinalIgnoreCase);
    }

    private static WindowsNeed Required(string reason, int? line)
    {
        return new WindowsNeed(WindowsRequirementType.Required, reason, line);
    }

    private static WindowsNeed Likely(string reason, int? line)
    {
        return new WindowsNeed(WindowsRequirementType.LikelyRequired, reason, line);
    }

    [GeneratedRegex(@"^net[1-4]\d{1,2}$", RegexOptions.IgnoreCase)]
    private static partial Regex OldNetFramework();
}

internal sealed record TestProjectAnswer(bool IsTestProject, string Reason);

/// <param name="Reason">What the project file has, such as "sets UseWPF". Empty when nothing needs Windows.</param>
internal sealed record WindowsNeed(WindowsRequirementType Requirement, string Reason, int? Line);
