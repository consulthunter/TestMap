using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using TestMap.Rules;

namespace TestMap.Services.StaticAnalysis;

/// <summary>
/// A project with several target frameworks is in a loaded solution once for each. This leaves the one that counts.
/// </summary>
internal static partial class ProjectFrameworks
{
    /// <summary>Takes out what isn't read, as <see cref="IStaticAnalysisWorkspace.ReadFor"/> says.</summary>
    /// <param name="solution">The solution as it was loaded.</param>
    /// <param name="frameworks">
    /// The framework for each project file. A project that isn't in here, or not in this framework, stays as it is.
    /// </param>
    public static Solution Choose(Solution solution, IReadOnlyDictionary<string, string> frameworks)
    {
        var others = new HashSet<ProjectId>();
        foreach (var versions in solution.Projects
                     .Where(x => x.FilePath != null)
                     .GroupBy(x => x.FilePath!, StringComparer.OrdinalIgnoreCase)
                     .Where(x => x.Count() > 1))
        {
            if (!frameworks.TryGetValue(versions.Key, out var framework) ||
                versions.FirstOrDefault(x => FrameworkOf(x).Equals(framework, StringComparison.OrdinalIgnoreCase)) is not { } own)
                continue;
            others.UnionWith(versions.Select(x => x.Id).Where(x => x != own.Id));
        }

        if (others.Count == 0) return solution;

        var graph = solution.GetProjectDependencyGraph();
        var used = solution.ProjectIds
            .Where(x => !others.Contains(x))
            .SelectMany(graph.GetProjectsThatThisProjectTransitivelyDependsOn)
            .ToHashSet();
        foreach (var id in others)
            solution = used.Contains(id) ? solution.WithProjectFilePath(id, null) : solution.RemoveProject(id);
        return solution;
    }

    /// <summary>The version of each project for the newest framework that was loaded, in the order of the solution.</summary>
    public static IEnumerable<Project> Newest(Solution solution)
    {
        return solution.Projects
            .GroupBy(x => x.FilePath ?? x.Id.ToString(), StringComparer.OrdinalIgnoreCase)
            .Select(versions =>
            {
                var newest = TargetFrameworks.Newest(versions.Select(FrameworkOf));
                return versions.First(x => FrameworkOf(x) == newest);
            });
    }

    /// <summary>Roslyn writes the framework behind the name, such as <c>Shop(net8.0)</c>, when a project has several.</summary>
    private static string FrameworkOf(Project project)
    {
        return FrameworkInName().Match(project.Name).Groups["framework"].Value;
    }

    [GeneratedRegex(@"\((?<framework>[^()]+)\)$")]
    private static partial Regex FrameworkInName();
}
