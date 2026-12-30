using Microsoft.CodeAnalysis;
using TestMap.Services.StaticAnalysis;

namespace TestMap.UnitTests.StaticAnalysis;

public sealed class ProjectFrameworksTests : IDisposable
{
    private readonly AdhocWorkspace _workspace = new();

    /// <summary>
    /// The tests use Shop as .NET 8, and Tax, which they use too, has it as .NET Standard. So that version stays for Tax, but
    /// nobody finds it by its path (#126).
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Choose_LeavesEachProjectOnceUnlessAnotherOneNeedsIt()
    {
        var solution = _workspace.CurrentSolution;
        var old = Add("Shop.csproj", "Shop(net472)");
        var standard = Add("Shop.csproj", "Shop(netstandard2.0)");
        var modern = Add("Shop.csproj", "Shop(net8.0)");
        var tax = Add("Tax.csproj", "Tax", standard);
        var oldTests = Add("Tests.csproj", "Tests(net472)", old, tax);
        var tests = Add("Tests.csproj", "Tests(net8.0)", modern, tax);

        var chosen = ProjectFrameworks.Choose(
            solution, new Dictionary<string, string> { ["Shop.csproj"] = "net8.0", ["Tests.csproj"] = "net8.0" });

        Assert.Equal([standard, modern, tax, tests], chosen.ProjectIds);
        Assert.DoesNotContain(oldTests, chosen.ProjectIds);
        Assert.Null(chosen.GetProject(standard)!.FilePath);
        Assert.Equal([modern, tax, tests], chosen.Projects.Where(x => x.FilePath != null).Select(x => x.Id));
        Assert.Equal(standard, Assert.Single(chosen.GetProject(tax)!.ProjectReferences).ProjectId);
        // Without a choice nothing is taken out, and neither is it for a framework that didn't load.
        Assert.Same(solution, ProjectFrameworks.Choose(solution, new Dictionary<string, string>()));
        Assert.Same(solution, ProjectFrameworks.Choose(
            solution, new Dictionary<string, string> { ["Shop.csproj"] = "net9.0", ["Tax.csproj"] = "net8.0" }));

        ProjectId Add(string path, string name, params ProjectId[] uses)
        {
            var id = ProjectId.CreateNewId();
            solution = solution.AddProject(ProjectInfo.Create(
                id, VersionStamp.Default, name, name.Split('(')[0], LanguageNames.CSharp, filePath: path,
                projectReferences: uses.Select(x => new ProjectReference(x))));
            return id;
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Newest_TakesEachProjectFileOnce()
    {
        var solution = _workspace.CurrentSolution;
        foreach (var (path, name) in new[]
                 {
                     ("A.csproj", "A(net472)"), ("B.csproj", "B"), ("A.csproj", "A(net10.0)"), ("A.csproj", "A(net8.0)")
                 })
            solution = solution.AddProject(ProjectInfo.Create(
                ProjectId.CreateNewId(), VersionStamp.Default, name, name, LanguageNames.CSharp, filePath: path));

        Assert.Equal(["A(net10.0)", "B"], ProjectFrameworks.Newest(solution).Select(x => x.Name));
    }

    public void Dispose()
    {
        _workspace.Dispose();
    }
}
