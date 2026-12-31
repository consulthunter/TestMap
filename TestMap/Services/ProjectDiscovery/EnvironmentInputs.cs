using TestMap.Models;
using TestMap.Models.Code;
using TestMap.Rules;
using TestMap.Services.ProjectDiscovery.Ci;

namespace TestMap.Services.ProjectDiscovery;

/// <summary>Puts together what the environment rules look at. The code analysis and the runs ask with the same.</summary>
internal static class EnvironmentInputs
{
    /// <param name="project">The repository.</param>
    /// <param name="solutions">The solutions to choose from.</param>
    /// <param name="repositoryImage">See <see cref="EnvironmentInput.RepositoryImage"/>.</param>
    public static EnvironmentInput Create(
        ProjectModel project,
        IReadOnlyList<string> solutions,
        Func<ImageDotNet, string?, IReadOnlyList<string>, string>? repositoryImage = null)
    {
        var root = project.DirectoryPath!;
        return new EnvironmentInput
        {
            RepositoryDirectory = root,
            Solutions = solutions.Select(InRepository).ToList(),
            ProjectsIn = SolutionsAt(project, solutions)
                .DistinctBy(x => InRepository(x.FilePath))
                .ToDictionary(
                    x => InRepository(x.FilePath),
                    x => (IReadOnlyList<string>)x.AllProjects.Select(InRepository).ToList()),
            Projects = ProjectsIn(project, solutions),
            Ci = CiWorkflowReader.Read(root),
            RepositoryImage = repositoryImage
        };

        string InRepository(string path)
        {
            return Path.GetRelativePath(root, path).Replace('\\', '/');
        }
    }

    public static IReadOnlyList<CSharpProjectModel> ProjectsIn(ProjectModel project, IReadOnlyList<string> solutions)
    {
        var paths = SolutionsAt(project, solutions)
            .SelectMany(solution => solution.AllProjects)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return project.Projects.Where(x => paths.Contains(x.FilePath)).ToList();
    }

    private static IEnumerable<CSharpSolutionModel> SolutionsAt(ProjectModel project, IReadOnlyList<string> solutions)
    {
        // By the whole path, because two folders can hold a solution with the same name.
        var paths = solutions.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return project.Solutions.Where(x => paths.Contains(Path.GetFullPath(x.FilePath)));
    }
}
