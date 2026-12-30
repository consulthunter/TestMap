using Microsoft.EntityFrameworkCore;
using TestMap.Models.Code;
using TestMap.Persistence.Ef.Entities.Code;

namespace TestMap.Persistence.Ef.Repositories.Code;

/// <summary>Saves the solutions of a repository with their projects, and which project refers to which.</summary>
public class ProjectStructureRepository(
    TestMapDbContext database, CSharpSolutionRepository solutions, CSharpProjectRepository projects)
{
    /// <summary>Saves everything that isn't there yet, and gives the models the ids of their rows.</summary>
    public async Task SaveAsync(
        IReadOnlyCollection<CSharpSolutionModel> solutionModels,
        IReadOnlyCollection<CSharpProjectModel> projectModels,
        CancellationToken cancellationToken = default)
    {
        foreach (var solution in solutionModels) solution.Id = await solutions.InsertOrUpdateAsync(solution);
        foreach (var project in projectModels)
        {
            // The first solution that has it is the one it is analyzed with.
            var solution = solutionModels.FirstOrDefault(x => x.Projects.Contains(project.FilePath));
            if (solution == null) continue;

            project.SolutionId = solution.Id;
            project.Id = await projects.InsertOrUpdateAsync(project);
        }

        var ids = projectModels
            .Where(x => x.Id != 0)
            .DistinctBy(x => x.FilePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.FilePath, x => x.Id, StringComparer.OrdinalIgnoreCase);

        var inSolutions = (await database.SolutionProjects.AsNoTracking().ToListAsync(cancellationToken))
            .Select(x => (x.SolutionId, x.ProjectId))
            .ToHashSet();
        foreach (var solution in solutionModels)
        foreach (var path in solution.AllProjects.Concat(solution.Projects))
            if (ids.TryGetValue(path, out var project) && inSolutions.Add((solution.Id, project)))
                database.SolutionProjects.Add(new SolutionProjectEntity { SolutionId = solution.Id, ProjectId = project });

        var references = (await database.ProjectReferences.AsNoTracking().ToListAsync(cancellationToken))
            .Select(x => (x.ProjectId, x.ReferencedProjectId))
            .ToHashSet();
        foreach (var project in projectModels.Where(x => x.Id != 0))
        foreach (var path in project.ProjectReferences)
            if (ids.TryGetValue(path, out var other) && references.Add((project.Id, other)))
                database.ProjectReferences.Add(
                    new ProjectReferenceEntity { ProjectId = project.Id, ReferencedProjectId = other });

        await database.SaveChangesAsync(cancellationToken);
    }
}
