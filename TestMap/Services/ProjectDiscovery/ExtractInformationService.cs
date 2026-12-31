/*
 * consulthunter
 * 2024-11-07
 * Finds and loads solutions
 * and their projects
 * BuildSolutionService.cs
 */

using System.Text.RegularExpressions;
using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;
using TestMap.App;
using TestMap.Models;
using TestMap.Models.Code;
using TestMap.Rules;
using TestMap.Services.StaticAnalysis;

namespace TestMap.Services.ProjectDiscovery;

public class ExtractInformationService(
    ProjectContext context,
    IProjectBuildAnalysisService projectBuildAnalysisService,
    IStaticAnalysisWorkspace staticAnalysisWorkspace) : IExtractInformationService
{
    private readonly List<string> _loadFailures = [];

    /// <summary>
    ///     Entry point for service
    /// </summary>
    /// <exception cref="InvalidOperationException">
    ///     A solution couldn't be loaded here. Going on would record the repository as if the projects of
    ///     that solution didn't exist.
    /// </exception>
    public virtual async Task ExtractInfoAsync()
    {
        _loadFailures.Clear();
        await FindAllSolutionFilesAsync();

        foreach (var pin in staticAnalysisWorkspace.IgnoredSdkPins)
            context.Project.Logger?.Warning(
                "{GlobalJsonPath} asks for .NET SDK {RequestedSdk}, which isn't installed. The projects were loaded for analysis with SDK {UsedSdk}; the tests still follow the file.",
                pin.GlobalJsonPath,
                pin.RequestedSdk,
                pin.UsedSdk);

        if (_loadFailures.Count == 0)
        {
            ChooseFrameworks();
            return;
        }

        var message = "The repository is stopped, because its projects can't all be loaded. " +
                      string.Join(" ", _loadFailures);
        context.Project.Logger?.Error("{LoadFailures}", message);
        throw new InvalidOperationException(message);
    }

    /// <summary>
    ///     Reads the code of every project for the target framework that the tests run as. That needs all projects,
    ///     and has to come before the first of them is analyzed.
    /// </summary>
    private void ChooseFrameworks()
    {
        if (context.Project.Projects.Count == 0) return;

        var input = EnvironmentInputs.Create(context.Project, context.Project.Solutions.Select(x => x.FilePath).ToList());
        var ofTests = EnvironmentRules.TargetFramework(input, CiRules.Job(input)).Value;
        foreach (var project in context.Project.Projects)
        {
            var framework = EnvironmentRules.ProjectFramework(project, ofTests);
            project.DefaultBuildTarget = project.BuildMetadata.DefaultBuildTarget = framework;
            if (project.BuildTargets.Count > 1)
                context.Project.Logger?.Information(
                    "The code of {ProjectFilePath} is read for {TargetFramework}, of {TargetFrameworks}.",
                    project.FilePath, framework, string.Join(", ", project.BuildTargets));
        }

        staticAnalysisWorkspace.ReadFor(
            context.Project.Projects.ToDictionary(x => x.FilePath, x => x.DefaultBuildTarget));
    }

    /// <summary>
    ///     Does a recursive search looking for
    ///     solution files in the repo
    /// </summary>
    private async Task FindAllSolutionFilesAsync()
    {
        if (!Path.Exists(context.Project.DirectoryPath)) return;

        var solutions = Directory.EnumerateFiles(context.Project.DirectoryPath, "*.sln", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(context.Project.DirectoryPath, "*.slnx", SearchOption.AllDirectories))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var solution in solutions)
        {
            context.Project.Logger?.Information($"Solution file found: {solution}");
            await LoadSolutionAsync(solution);
        }

        if (solutions.Count > 0 && _loadFailures.Count == 0 && context.Project.Solutions.Count == 0)
            _loadFailures.Add($"None of its {solutions.Count} solution files is valid.");
    }

    /// <summary>
    ///     Opens the solution and loads the projects
    ///     associated with the solution
    /// </summary>
    private async Task LoadSolutionAsync(string solutionPath)
    {
        try
        {
            context.Project.Logger?.Information($"Loading solution {solutionPath}");

            var solution = await staticAnalysisWorkspace.OpenSolutionAsync(solutionPath);
            // Each project file once, though a solution has a project for each of its target frameworks.
            var projects = ProjectFrameworks.Newest(solution).ToList();
            List<string> solutionProjects = new();
            List<string> allProjects = new();

            foreach (var project in projects)
            {
                var documents = GetDocuments(project);
                var buildMetadata = await projectBuildAnalysisService.AnalyzeAsync(project);

                if (project.FilePath == null)
                {
                    context.Project.Logger?.Warning($"Project {project.Id} filepath is null.");
                    continue;
                }

                var buildTargets = buildMetadata.BuildTargets;
                var analysisProject = new CSharpProjectModel(
                    GetProjectReferences(solution, project),
                    documents,
                    buildTargets,
                    buildMetadata,
                    filePath: project.FilePath,
                    defaultBuildTarget: buildMetadata.DefaultBuildTarget);

                var filepath = project.FilePath;
                if (!allProjects.Contains(filepath)) allProjects.Add(filepath);

                if (!context.Project.Projects.Exists(proj => proj.FilePath == filepath) &&
                    !solutionProjects.Exists(path => path == filepath))
                {
                    context.Project.Projects.Add(analysisProject);
                    solutionProjects.Add(filepath);
                    context.Project.Logger?.Information($"Project metadata: {buildMetadata.Notes}");
                }
                else
                {
                    context.Project.Logger?.Warning($"Project {project.Id} filepath already exists in the list.");
                }
            }

            if (!context.Project.Solutions.Exists(sol => sol.FilePath == (solution.FilePath ?? solutionPath)))
            {
                var analysisSolution =
                    new CSharpSolutionModel(solutionProjects, filePath: solution.FilePath ?? solutionPath)
                    {
                        AllProjects = allProjects
                    };
                context.Project.Solutions.Add(analysisSolution);
            }
            else
            {
                context.Project.Logger?.Warning($"Solution {solution.FilePath} already exists in the list.");
            }
        }
        catch (Exception ex) when (ex is FormatException or XmlException)
        {
            // The file itself is broken. Repositories keep such files on purpose, as test data.
            context.Project.Logger?.Warning(ex, "Skipping {SolutionPath}: it isn't a valid solution file.", solutionPath);
        }
        catch (Exception ex)
        {
            context.Project.Logger?.Error(ex, "Failed to load solution {SolutionPath}", solutionPath);
            _loadFailures.Add($"{Path.GetFileName(solutionPath)}: {ex.Message}");
        }

        context.Project.Logger?.Information($"Loading {solutionPath} finished.");
    }

    /// <summary>
    ///     Loads references project references
    ///     both inside and outside of the solution
    /// </summary>
    private List<string> GetProjectReferences(Solution solution, Project project)
    {
        List<string> projectReferences = new();
        if (project.AllProjectReferences.Any())
            foreach (var projectReference in project.AllProjectReferences)
            {
                var referencedProject = solution.GetProject(projectReference.ProjectId);
                if (referencedProject?.FilePath != null)
                {
                    if (!projectReferences.Contains(referencedProject.FilePath))
                        projectReferences.Add(referencedProject.FilePath);
                    else
                        context.Project.Logger?.Information(
                            $"Skipping project {referencedProject}. Already in project references.");
                }
                else
                {
                    try
                    {
                        var projectRefId = projectReference.ProjectId.ToString();
                        var pattern = @"-\s+(.+\.csproj)";
                        var match = Regex.Match(projectRefId, pattern);

                        if (match.Success)
                        {
                            var filepath = match.Groups[1].Value;
                            var parts = filepath.Split('\\', '/');

                            if (parts.Length > 2)
                            {
                                var trimmedPath = string.Join("\\", parts[2..]);
                                var fullRefPath = Path.Combine(context.Project.DirectoryPath, trimmedPath);

                                if (File.Exists(fullRefPath) && !projectReferences.Contains(fullRefPath))
                                    projectReferences.Add(fullRefPath);
                            }
                            else
                            {
                                context.Project.Logger?.Warning(
                                    $"Cannot trim the first two directories from filepath: {filepath}");
                            }
                        }
                        else
                        {
                            context.Project.Logger?.Error("No filepath found.");
                        }
                    }
                    catch (Exception ex)
                    {
                        context.Project.Logger?.Error(
                            $"Couldn't extract project reference {projectReference.ProjectId}: {ex.Message}");
                    }
                }
            }

        return projectReferences;
    }

    private static List<string> GetDocuments(Project project)
    {
        List<string> documents = new();
        var docs = project.Documents.Where(doc => doc.FilePath != null).Select(doc => doc.FilePath).ToList();
        documents.AddRange(docs!);
        return documents;
    }
}