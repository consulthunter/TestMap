using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Models.Code;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Repositories.Code;

namespace TestMap.UnitTests.Persistence;

[Trait("Category", "Unit")]
public sealed class ProjectStructureRepositoryTests
{
    /// <summary>B is in both solutions, and is analyzed with the first. Saving again adds nothing.</summary>
    [Fact]
    public async Task SaveAsync_KeepsEverySolutionOfAProjectAndEveryReference()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new TestMapDbContext(
            new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var repository = new ProjectStructureRepository(
            db, new CSharpSolutionRepository(db), new CSharpProjectRepository(db));
        CSharpSolutionModel[] solutions =
        [
            new(["src/A.csproj", "src/B.csproj"], filePath: "one.sln"),
            new(["tests/T.csproj"], filePath: "two.sln") { AllProjects = ["src/B.csproj", "tests/T.csproj"] }
        ];
        CSharpProjectModel[] projects =
        [
            new([], [], [], filePath: "src/A.csproj"),
            new(["src/A.csproj", "elsewhere/X.csproj"], [], [], filePath: "src/B.csproj"),
            new(["src/B.csproj"], [], [], new ProjectBuildMetadataModel { IsTestProject = true },
                filePath: "tests/T.csproj")
        ];

        await repository.SaveAsync(solutions, projects);
        await repository.SaveAsync(solutions, projects);

        var names = await db.CSharpProjects.ToDictionaryAsync(x => x.Id, x => Path.GetFileNameWithoutExtension(x.FilePath));
        Assert.Equal(["one A", "one B", "two B", "two T"], (await db.SolutionProjects.ToListAsync())
            .Select(x => $"{(x.SolutionId == solutions[0].Id ? "one" : "two")} {names[x.ProjectId]}").Order());
        Assert.Equal(["B A", "T B"], (await db.ProjectReferences.ToListAsync())
            .Select(x => $"{names[x.ProjectId]} {names[x.ReferencedProjectId]}").Order());
        Assert.Equal(solutions[0].Id, projects[1].SolutionId);
        Assert.Equal("T", names[(await db.CSharpProjects.SingleAsync(x => x.IsTestProject)).Id]);
    }
}
