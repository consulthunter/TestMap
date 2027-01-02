using Microsoft.EntityFrameworkCore;
using TestMap.App;
using TestMap.Models.Code;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Repositories.Testing;
using TestMap.Services.StaticAnalysis;
using TestMap.Services.StaticAnalysis.Enrichment;

namespace TestMap.Experiments.Measurement;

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
    /// The tests of this attempt that the repository didn't have: no test of the same class has the same signature. A test
    /// that the attempt only changed isn't new. Rows of earlier attempts stay in the database, so the row has to belong to
    /// this attempt, and this analysis has to have seen it.
    /// </summary>
    internal async Task<IReadOnlyList<PatchTest>> FindNewTestsAsync(
        MemberAnalysisOrigin origin, IReadOnlySet<int> seen, CancellationToken cancellationToken)
    {
        // A class of the repository keeps its row in an attempt, so the two tests have the same class there.
        var members = await database.Members
            .Where(x => x.IsTestMember && x.Kind == "method" &&
                        x.OriginKind == origin.Kind && x.OriginAttemptId == origin.AttemptId &&
                        !database.Members.Any(old =>
                            old.ObjectEntityId == x.ObjectEntityId && old.Signature == x.Signature &&
                            old.OriginKind == MemberOrigin.Baseline))
            .OrderBy(x => x.Name).ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);
        var tests = members.Where(x => seen.Contains(x.Id)).ToList();
        foreach (var test in tests) test.IsGenerated = true;
        await database.SaveChangesAsync(cancellationToken);

        var counted = await assertions.GetForMembersAsync(tests.Select(x => x.Id).ToList(), cancellationToken);
        return tests.Select(x => new PatchTest(x.Id, x.Name, counted.GetValueOrDefault(x.Id))).ToList();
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
