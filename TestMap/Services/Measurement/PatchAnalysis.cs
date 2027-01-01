using LibGit2Sharp;
using Microsoft.EntityFrameworkCore;
using TestMap.App;
using TestMap.Models.Code;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Repositories.Testing;
using TestMap.Services.StaticAnalysis;
using TestMap.Services.StaticAnalysis.Enrichment;

namespace TestMap.Services.Measurement;

/// <summary>Reads the code of a patch from the checkout: the code graph, the code metrics, the test smells, and which tests are new.</summary>
public sealed class PatchAnalysis(
    ProjectContext context,
    TestMapDbContext database,
    IAnalyzeProjectService analyzeProject,
    ICodeMetricsService codeMetrics,
    ITestSmellService testSmells,
    TestAssertionStrengthRepository assertions)
{
    /// <returns>The tests that the patch added.</returns>
    public async Task<IReadOnlyList<PatchTest>> AnalyzeAsync(
        string testProjectPath, MemberAnalysisOrigin origin, CancellationToken cancellationToken = default)
    {
        var path = Path.GetFullPath(testProjectPath);
        var testProject = context.Project.Projects.FirstOrDefault(x =>
            string.Equals(Path.GetFullPath(x.FilePath), path, StringComparison.OrdinalIgnoreCase));
        if (testProject == null)
        {
            context.Project.Logger?.Warning(
                "The code of the patch isn't analyzed, because the analysis of the repository didn't have {Project}.", path);
            return [];
        }

        // Production projects come before the projects that use them, so that a call from a test finds the method.
        var memberIds = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var project in DependenciesFirst(context.Project.Projects))
            await analyzeProject.AnalyzeProjectAsync(project, memberIds, origin);
        await analyzeProject.RefreshSourceTestMappingsAsync(memberIds.Values, origin, cancellationToken);
        await codeMetrics.CollectCodeMetricsAsync(testProject, origin, cancellationToken);
        if (context.Project.DbId != 0)
            await testSmells.CollectAsync(testProjectPath, origin, cancellationToken);

        return await FindNewTestsAsync(origin, memberIds.Values.ToHashSet(), cancellationToken);
    }

    /// <summary>
    /// The tests whose declaration starts on a line that the patch added. Three things have to agree, because rows of earlier
    /// attempts stay in the database: the row belongs to this attempt, this analysis saw it, and the line is new.
    /// </summary>
    internal async Task<IReadOnlyList<PatchTest>> FindNewTestsAsync(
        MemberAnalysisOrigin origin, IReadOnlySet<int> seen, CancellationToken cancellationToken)
    {
        var added = ReadAddedLines(context.Project.DirectoryPath!);
        if (added.Count == 0) return [];

        var members = await (
            from member in database.Members
            join type in database.Objects on member.ObjectEntityId equals type.Id
            join file in database.Files on type.FileId equals file.Id
            where member.IsTestMember && member.Kind == "method" &&
                  member.OriginKind == origin.Kind && member.OriginAttemptId == origin.AttemptId
            orderby member.Name, member.Id
            select new { Member = member, file.FilePath }).ToListAsync(cancellationToken);
        var tests = members
            .Where(x => seen.Contains(x.Member.Id) &&
                        added.TryGetValue(Path.GetFullPath(x.FilePath), out var lines) &&
                        // Lines of the analysis start at 0, and git's at 1.
                        lines.Contains(x.Member.Location.StartLineNumber + 1))
            .Select(x => x.Member)
            .ToList();
        foreach (var test in tests) test.IsGenerated = true;
        await database.SaveChangesAsync(cancellationToken);

        var counted = await assertions.GetForMembersAsync(tests.Select(x => x.Id).ToList(), cancellationToken);
        return tests.Select(x => new PatchTest(x.Id, x.Name, counted.GetValueOrDefault(x.Id))).ToList();
    }

    /// <returns>For each changed file by its full path, the numbers of its new lines. They start at 1.</returns>
    internal static IReadOnlyDictionary<string, IReadOnlySet<int>> ReadAddedLines(string directory)
    {
        using var repository = new Repository(directory);
        var patch = repository.Diff.Compare<Patch>(
            repository.Head.Tip.Tree, DiffTargets.WorkingDirectory, ["*.cs"], null, new CompareOptions { ContextLines = 0 });
        return patch
            .Where(x => x.Status != ChangeKind.Deleted && x.AddedLines.Count > 0)
            .ToDictionary(
                x => Path.GetFullPath(Path.Combine(directory, x.Path)),
                IReadOnlySet<int> (x) => x.AddedLines.Select(line => line.LineNumber).ToHashSet(),
                StringComparer.OrdinalIgnoreCase);
    }

    internal static IReadOnlyList<CSharpProjectModel> DependenciesFirst(IReadOnlyList<CSharpProjectModel> projects)
    {
        var byPath = projects.ToDictionary(x => x.FilePath, StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<CSharpProjectModel>(projects.Count);
        foreach (var project in projects) Visit(project);
        return result;

        void Visit(CSharpProjectModel project)
        {
            if (!visited.Add(project.FilePath)) return;
            foreach (var reference in project.ProjectReferences)
                if (byPath.TryGetValue(reference, out var dependency))
                    Visit(dependency);
            result.Add(project);
        }
    }
}
