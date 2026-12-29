using System.Runtime.CompilerServices;
using Microsoft.Build.Definition;
using Microsoft.Build.Evaluation;
using Microsoft.Build.Execution;

namespace TestMap.Services.ProjectDiscovery;

/// <summary>
/// Asks MSBuild for a project as it is after all its imported files. Nothing is built: MSBuild only reads the files and
/// works out the properties and items. The packages have to be restored first, since some of them set properties too.
/// </summary>
internal sealed class FinishedProjectReader
{
    private static readonly string[] Names = ["IsTestProject", "IsTestingPlatformApplication"];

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

        // A project for several target frameworks has its packages only once one of them is chosen.
        if (project.GetPropertyValue("TargetFramework").Length == 0 &&
            project.GetPropertyValue("TargetFrameworks").Split(
                ';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is [var first, ..])
            project = Load(path, first, projects);

        return new FinishedProject(
            Names.ToDictionary(x => x, x => project.GetPropertyValue(x).Trim(), StringComparer.OrdinalIgnoreCase),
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

    private static ProjectInstance Load(string path, string? targetFramework, ProjectCollection projects)
    {
        var properties = new Dictionary<string, string>();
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
}
