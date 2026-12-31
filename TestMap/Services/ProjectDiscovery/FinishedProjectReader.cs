using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.Build.Definition;
using Microsoft.Build.Evaluation;
using Microsoft.Build.Execution;
using TestMap.Rules;

namespace TestMap.Services.ProjectDiscovery;

/// <summary>
/// Asks MSBuild for a project as it is after all its imported files. Nothing is built: MSBuild only reads the files and
/// works out the properties and items. The packages have to be restored first, since some of them set properties too.
/// </summary>
internal sealed partial class FinishedProjectReader
{
    private static readonly string[] Names = ["IsTestProject", "IsTestingPlatformApplication"];

    /// <summary>What MSBuild calls the two systems in <c>$(OS)</c>.</summary>
    private const string Linux = "Unix";
    private const string Windows = "Windows_NT";

    private readonly Dictionary<string, FinishedProject> _read = new(StringComparer.OrdinalIgnoreCase);

    public FinishedProject Read(string projectFilePath)
    {
        var path = Path.GetFullPath(projectFilePath);
        if (_read.TryGetValue(path, out var known)) return known;

        FinishedProject project;
        try
        {
            project = Evaluate(path);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // MSBuild is loaded from the .NET SDK, so its own exceptions can't be named here. Whatever it is, the
            // project file still tells something, and the reason is saved.
            project = ReadFileAlone(path, FirstLineOf(exception));
        }

        return _read[path] = project;
    }

    /// <summary>Its own method, so that a machine where MSBuild wasn't found fails here and not in the caller.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static FinishedProject Evaluate(string path)
    {
        using var projects = new ProjectCollection();
        var project = Load(path, null, projects);
        var frameworks = FrameworksOn(Linux, path, project, projects);
        if (frameworks.Count == 0) frameworks = FrameworksOn(Windows, path, project, projects);

        // A project for several target frameworks has its packages only once one of them is chosen.
        if (project.GetPropertyValue("TargetFramework").Length == 0 && TargetFrameworks.Newest(frameworks) is { } newest)
            project = Load(path, newest, projects);

        return new FinishedProject(
            Names.ToDictionary(x => x, x => project.GetPropertyValue(x).Trim(), StringComparer.OrdinalIgnoreCase),
            frameworks,
            ItemsOf("PackageReference"),
            ItemsOf("Reference").Select(SimpleName).ToList(),
            project.GetItems("ProjectReference").Select(x => x.GetMetadataValue("FullPath")).ToList());

        List<string> ItemsOf(string type)
        {
            return project.GetItems(type)
                .Select(x => x.EvaluatedInclude)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    /// <summary>
    /// The tests run in a container, whose system can be another one than this machine's. A project can list more frameworks
    /// on Windows, so MSBuild is told the system. It can't be told for <c>IsOSPlatform</c>, which always asks this machine.
    /// </summary>
    /// <param name="project">The project as this machine has it.</param>
    private static List<string> FrameworksOn(
        string system, string path, ProjectInstance project, ProjectCollection projects)
    {
        if (system != (OperatingSystem.IsWindows() ? Windows : Linux)) project = Load(path, null, projects, system);
        // An SDK project always has a TargetFrameworkVersion, also when it names no framework.
        var isSdkProject = project.GetPropertyValue("UsingMicrosoftNETSdk") == "true";
        return ReadFrameworks(name =>
            isSdkProject && name == "TargetFrameworkVersion" ? string.Empty : project.GetPropertyValue(name));
    }

    /// <summary>One framework, or the list of several, or the version that an older project file has.</summary>
    private static List<string> ReadFrameworks(Func<string, string> valueOf)
    {
        foreach (var name in new[] { "TargetFramework", "TargetFrameworks" })
        {
            // Without MSBuild, a list can still have a name in it that only MSBuild can fill in.
            var frameworks = ProjectRules.SplitList(valueOf(name)).Where(x => !x.Contains('$')).ToList();
            if (frameworks.Count > 0) return frameworks;
        }

        var version = NormalizeTargetFrameworkVersion(valueOf("TargetFrameworkVersion"));
        return version.Length > 0 ? [version] : [];
    }

    /// <summary>Turns the <c>v4.7.2</c> of an older project file into <c>net472</c>.</summary>
    private static string NormalizeTargetFrameworkVersion(string value)
    {
        var match = OldVersion().Match(value.Trim());
        if (!match.Success) return string.Empty;

        var minor = match.Groups["minor"].Success ? match.Groups["minor"].Value : "0";
        return $"net{match.Groups["major"].Value}{minor}{match.Groups["patch"].Value}";
    }

    private static ProjectInstance Load(
        string path, string? targetFramework, ProjectCollection projects, string? system = null)
    {
        var properties = new Dictionary<string, string>();
        if (system != null) properties["OS"] = system;
        if (!OperatingSystem.IsWindows()) properties["EnableWindowsTargeting"] = "true";
        if (targetFramework != null) properties["TargetFramework"] = targetFramework;
        return ProjectInstance.FromFile(path, new ProjectOptions
        {
            GlobalProperties = properties,
            ProjectCollection = projects,
            LoadSettings = ProjectLoadSettings.IgnoreMissingImports | ProjectLoadSettings.IgnoreEmptyImports |
                           ProjectLoadSettings.IgnoreInvalidImports
        });
    }

    private static FinishedProject ReadFileAlone(string path, string problem)
    {
        var file = ProjectFileAnalysis.Read(path);
        return new FinishedProject(
            Names.ToDictionary(x => x, file.GetProperty, StringComparer.OrdinalIgnoreCase),
            ReadFrameworks(file.GetProperty),
            file.PackageReferences.Select(x => x.Value).ToList(),
            [],
            [],
            problem);
    }

    /// <summary>An older project file writes <c>nunit.framework, Version=3.13.0.0, Culture=neutral</c>.</summary>
    private static string SimpleName(string reference)
    {
        return reference.Split(',')[0].Trim();
    }

    private static string FirstLineOf(Exception exception)
    {
        return $"MSBuild couldn't read it: {exception.Message.Split('\n')[0].Trim()}";
    }

    [GeneratedRegex(@"^v?(?<major>\d+)(?:\.(?<minor>\d+))?(?:\.(?<patch>\d+))?$", RegexOptions.IgnoreCase)]
    private static partial Regex OldVersion();
}
