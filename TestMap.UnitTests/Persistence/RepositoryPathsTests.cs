using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Paths;

namespace TestMap.UnitTests.Persistence;

[Trait("Category", "Unit")]
public sealed class RepositoryPathsTests
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "checkout"));

    [Theory]
    [InlineData("src/A.cs", "src/A.cs")]
    [InlineData("src\\A.cs", "src/A.cs")]
    [InlineData("/app/project/src/A.cs", "src/A.cs")]
    [InlineData("C:\\app\\project\\src\\A.cs", "src/A.cs")]
    [InlineData("/app/project", ".")]
    [InlineData("/app/projects/A.cs", "/app/projects/A.cs")]
    [InlineData("", "")]
    public void ToSaved_StartsAtTheTopOfTheRepository(string path, string expected)
    {
        Assert.Equal(expected, new RepositoryPaths(Root).ToSaved(path));
    }

    [Fact]
    public void ToSaved_AndBack_GivesTheFullPath()
    {
        var paths = new RepositoryPaths(Root + Path.DirectorySeparatorChar);
        var file = Path.Combine(Root, "src", "A.cs");
        var outside = Path.Combine(Root + "-other", "A.cs");

        Assert.Equal("src/A.cs", paths.ToSaved(file));
        Assert.Equal(file, paths.ToFull("src/A.cs"));
        Assert.Equal(".", paths.ToSaved(Root));
        Assert.Equal(Root, paths.ToFull("."));
        Assert.Equal(outside, paths.ToFull(paths.ToSaved(outside)));
    }

    /// <summary>A database that moved to another folder means the files there. EF keeps one model for each checkout.</summary>
    [Fact]
    public async Task Database_OpenedForAnotherCheckout_GivesItsPaths()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var file = Path.Combine(Root, "a.sln");
        await using (var db = Open(Root))
        {
            await db.Database.EnsureCreatedAsync();
            db.CSharpSolutions.Add(new CSharpSolutionEntity { FilePath = file });
            await db.SaveChangesAsync();
            db.CSharpProjects.Add(new CSharpProjectEntity
            {
                SolutionId = 1, FilePath = Path.Combine(Root, "A.csproj"),
                BuildMetadata = { GlobalJsonPath = Path.Combine(Root, "global.json") }
            });
            await db.SaveChangesAsync();
            Assert.Equal(1, await db.CSharpSolutions.CountAsync(x => x.FilePath == file));
        }

        await using var plain = Open(null);
        Assert.Equal("a.sln", (await plain.CSharpSolutions.SingleAsync()).FilePath);
        Assert.Equal("global.json", (await plain.CSharpProjects.SingleAsync()).BuildMetadata.GlobalJsonPath);
        await using var moved = Open(Root + "-moved");
        Assert.Equal(Path.Combine(Root + "-moved", "global.json"),
            (await moved.CSharpProjects.SingleAsync()).BuildMetadata.GlobalJsonPath);
        Assert.Equal(Path.Combine(Root + "-moved", "a.sln"), (await moved.CSharpSolutions.SingleAsync()).FilePath);

        TestMapDbContext Open(string? root) => new(
            new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).Options, new RepositoryPaths(root));
    }
}
