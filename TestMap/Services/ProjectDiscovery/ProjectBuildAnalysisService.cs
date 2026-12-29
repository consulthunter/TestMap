using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using TestMap.Models.Code;
using TestMap.Rules;
using TestMap.Services.StaticAnalysis.TestDetection;

namespace TestMap.Services.ProjectDiscovery;

public partial class ProjectBuildAnalysisService : IProjectBuildAnalysisService
{
    private static readonly HashSet<string> UnsupportedWorkloadPlatforms = new(StringComparer.OrdinalIgnoreCase)
    {
        "android",
        "browser",
        "ios",
        "maccatalyst",
        "macos",
        "tvos",
        "wasm"
    };

    private readonly FinishedProjectReader _finishedProjects = new();

    public async Task<ProjectBuildMetadataModel> AnalyzeAsync(Project project)
    {
        if (string.IsNullOrWhiteSpace(project.FilePath) || !File.Exists(project.FilePath))
            return new ProjectBuildMetadataModel { Notes = "Project file path is missing." };

        var projectFile = ProjectFileAnalysis.Read(project.FilePath);
        var nearestGlobalJson = FindNearestGlobalJson(project.FilePath);
        var sdkVersion = GlobalJsonSdk.Read(nearestGlobalJson).Version;
        var (buildTargets, buildTargetsLine) = ReadBuildTargets(projectFile);
        var targetPlatformIdentifier = projectFile.GetProperty("TargetPlatformIdentifier");
        var finished = _finishedProjects.Read(project.FilePath);
        var testFrameworks = FindTestFrameworks(project, finished);
        // A project without a framework can't hold a test, and compiling every project here would take long.
        var exampleTest = testFrameworks.Count == 0
            ? null
            : await ProjectTestFinder.FindTestAsync(project, testFrameworks);
        var testProject = ProjectRules.TestProject(finished, testFrameworks, exampleTest);
        var windows = ProjectRules.WindowsRequirement(projectFile, buildTargets, buildTargetsLine);
        var executionSupport = ResolveExecutionSupport(buildTargets, targetPlatformIdentifier);
        var coverageCollector = ResolveCoverageCollector(projectFile);

        return new ProjectBuildMetadataModel
        {
            BuildTargets = buildTargets,
            BuildTargetsLine = buildTargetsLine,
            DefaultBuildTarget = buildTargets.FirstOrDefault() ?? string.Empty,
            GlobalJsonPath = nearestGlobalJson ?? string.Empty,
            SdkVersion = sdkVersion,
            RuntimeIdentifier = projectFile.GetProperty("RuntimeIdentifier"),
            RuntimeIdentifiers = ProjectRules.SplitList(projectFile.GetProperty("RuntimeIdentifiers")),
            TargetPlatformIdentifier = targetPlatformIdentifier,
            IsTestProject = testProject.IsTestProject,
            TestProjectReason = testProject.Reason,
            TestFrameworks = testFrameworks,
            ProjectSource = finished.Source,
            ProjectSourceReason = finished.Problem,
            UsesWindowsDesktop = IsTrue(projectFile.GetProperty("UseWPF")) ||
                                 IsTrue(projectFile.GetProperty("UseWindowsForms")),
            WindowsRequirement = windows.Requirement,
            WindowsRequirementReason = windows.Reason,
            WindowsRequirementLine = windows.Line,
            ExecutionSupport = executionSupport,
            CoverageCollector = coverageCollector,
            Notes = BuildNotes(
                sdkVersion,
                nearestGlobalJson,
                buildTargets,
                coverageCollector,
                windows.Requirement,
                executionSupport)
        };
    }

    /// <summary>
    /// The frameworks that the compiler gets. When there are none, the packages may just not have loaded: then the ones that
    /// the project and the projects it uses ask for.
    /// </summary>
    private List<string> FindTestFrameworks(Project project, FinishedProject finished)
    {
        var loaded = ProjectTestFinder.FindFrameworks(project);
        if (loaded.Count > 0) return loaded.ToList();

        var named = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var open = new Stack<FinishedProject>([finished]);
        while (open.TryPop(out var current))
        {
            named.UnionWith(current.Packages.Select(TestFramework.FromPackage)
                .Concat(current.References.Select(TestFramework.FromAssembly))
                .OfType<TestFramework>()
                .Select(x => x.Name));
            foreach (var path in current.ProjectReferences)
                if (seen.Add(path) && File.Exists(path)) open.Push(_finishedProjects.Read(path));
        }

        return named.Order(StringComparer.Ordinal).ToList();
    }

    private static (List<string> Targets, int? Line) ReadBuildTargets(ProjectFileAnalysis projectFile)
    {
        foreach (var name in new[] { "TargetFramework", "TargetFrameworks" })
        {
            var targets = ProjectRules.SplitList(projectFile.GetProperty(name));
            if (targets.Count > 0) return (targets, projectFile.GetPropertyLine(name));
        }

        var version = NormalizeTargetFrameworkVersion(projectFile.GetProperty("TargetFrameworkVersion"));
        return version.Length > 0
            ? ([version], projectFile.GetPropertyLine("TargetFrameworkVersion"))
            : ([], null);
    }

    /// <summary>Turns the <c>v4.7.2</c> of an older project file into <c>net472</c>.</summary>
    private static string NormalizeTargetFrameworkVersion(string value)
    {
        var match = Regex.Match(value.Trim(), @"^v?(?<major>\d+)(?:\.(?<minor>\d+))?(?:\.(?<patch>\d+))?$",
            RegexOptions.IgnoreCase);
        if (!match.Success) return string.Empty;

        var minor = match.Groups["minor"].Success ? match.Groups["minor"].Value : "0";
        return $"net{match.Groups["major"].Value}{minor}{match.Groups["patch"].Value}";
    }

    private static ExecutionSupportType ResolveExecutionSupport(
        IReadOnlyList<string> buildTargets,
        string targetPlatformIdentifier)
    {
        var otherPlatforms = buildTargets
            .Select(target => TargetPlatform().Match(target.Trim()).Groups["platform"].Value)
            .Append(targetPlatformIdentifier)
            .Where(platform => !string.IsNullOrWhiteSpace(platform) &&
                               !platform.Equals("windows", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (otherPlatforms.Any(UnsupportedWorkloadPlatforms.Contains)) return ExecutionSupportType.UnsupportedWorkload;
        if (otherPlatforms.Count > 0) return ExecutionSupportType.UnsupportedPlatform;
        return buildTargets.Count > 0 ? ExecutionSupportType.Supported : ExecutionSupportType.Unknown;
    }

    private static CoverageCollectorType ResolveCoverageCollector(ProjectFileAnalysis projectFile)
    {
        if (HasPackage("coverlet.collector")) return CoverageCollectorType.Coverlet;
        return HasPackage("Microsoft.CodeCoverage") || HasPackage("Microsoft.Testing.Extensions.CodeCoverage")
            ? CoverageCollectorType.MicrosoftCodeCoverage
            : CoverageCollectorType.Unknown;

        bool HasPackage(string name)
        {
            return projectFile.PackageReferences.Any(x => x.Value.Equals(name, StringComparison.OrdinalIgnoreCase));
        }
    }

    private static string? FindNearestGlobalJson(string projectFilePath)
    {
        var directory = Path.GetDirectoryName(projectFilePath);

        while (!string.IsNullOrWhiteSpace(directory))
        {
            var candidate = Path.Combine(directory, "global.json");
            if (File.Exists(candidate)) return candidate;

            directory = Directory.GetParent(directory)?.FullName;
        }

        return null;
    }

    private static string BuildNotes(
        string sdkVersion,
        string? globalJsonPath,
        List<string> buildTargets,
        CoverageCollectorType coverageCollector,
        WindowsRequirementType windowsRequirement,
        ExecutionSupportType executionSupport)
    {
        var parts = new List<string>();

        if (!string.IsNullOrWhiteSpace(sdkVersion)) parts.Add($"SDK {sdkVersion}");

        if (!string.IsNullOrWhiteSpace(globalJsonPath)) parts.Add($"global.json: {globalJsonPath}");

        if (buildTargets.Count > 0) parts.Add($"targets: {string.Join(", ", buildTargets)}");

        parts.Add($"coverage: {coverageCollector}");
        parts.Add($"windows: {windowsRequirement}");
        parts.Add($"support: {executionSupport}");

        return string.Join(" | ", parts);
    }

    private static bool IsTrue(string value)
    {
        return value.Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"^net\d+(?:\.\d+)?-(?<platform>[a-z]+)", RegexOptions.IgnoreCase)]
    private static partial Regex TargetPlatform();
}
