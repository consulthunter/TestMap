using System.Text.RegularExpressions;
using TestMap.Models.Code;
using TestMap.Services.ProjectDiscovery;

namespace TestMap.Rules;

/// <summary>What one project file says about how its project has to be built and tested.</summary>
internal static partial class ProjectRules
{
    private static readonly string[] TestPackageMarkers =
    [
        "microsoft.net.test.sdk",
        "xunit",
        "nunit",
        "mstest.testframework",
        "mstest"
    ];

    /// <returns>Why this is a test project, or null when it isn't one.</returns>
    [Rule(RuleGroup.Environment, 1, "test-projects", "Which projects hold tests?",
        Steps =
        [
            "The project file sets `IsTestProject` to true.",
            "The project's name ends with `.Tests`.",
            "It references a package with `Microsoft.NET.Test.Sdk`, `xunit`, `nunit` or `mstest` in its name.",
            "Otherwise it isn't a test project."
        ],
        Notes =
        [
            "The third step also finds a helper library that references xUnit but holds no test."
        ],
        Recorded = "`csharp_projects.build_metadata`: `IsTestProject` and `TestProjectReason`")]
    public static string? TestProjectReason(string projectName, ProjectFileAnalysis projectFile)
    {
        if (projectFile.GetProperty("IsTestProject").Equals("true", StringComparison.OrdinalIgnoreCase))
            return "The project file sets IsTestProject.";

        if (projectName.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase))
            return "The project's name ends with .Tests.";

        var package = projectFile.PackageReferences.FirstOrDefault(x =>
            TestPackageMarkers.Any(marker => x.Value.Contains(marker, StringComparison.OrdinalIgnoreCase)));
        return package == null ? null : $"The project references {package.Value}.";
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

/// <param name="Reason">What the project file has, such as "sets UseWPF". Empty when nothing needs Windows.</param>
internal sealed record WindowsNeed(WindowsRequirementType Requirement, string Reason, int? Line);
