using TestMap.App;
using TestMap.Models;
using TestMap.Models.Configuration;
using TestMap.Services.TestExecution.Images;

namespace TestMap.UnitTests.TestExecution.Images;

[Trait("Category", "Unit")]
public sealed class KnownFlakyTestsTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("testmap-flaky-");

    public void Dispose()
    {
        _folder.Delete(true);
    }

    /// <summary>The names as a runner shows them: the whole one for xUnit, the method for NUnit, and by method for cases that change.</summary>
    [Theory]
    [InlineData("bin/a.tests.dll Shop.PriceTests Shop.PriceTests.Of", true)]
    [InlineData("bin/a.tests.dll Shop.PriceTests Shop.PriceTests.Of(count: 1, name: \"x.Of\")", true)]
    [InlineData("bin/a.tests.dll Shop.PriceTests Of(1)", true)]
    [InlineData("bin/a.tests.dll Shop.PriceTests.Of", true)]
    [InlineData("bin/a.tests.dll Shop.PriceTests Shop.PriceTests.Of_Many", false)]
    [InlineData("bin/a.tests.dll Other.Shop.PriceTests Of", false)]
    [InlineData("bin/a.tests.dll Shop.PriceTests Not.Of", false)]
    public void ATest_IsFoundByItsClassAndMethod(string name, bool isFlaky)
    {
        Assert.Equal(isFlaky, new KnownFlakyTests([name], true).Contains("Shop.PriceTests", "Of"));
    }

    [Fact]
    public void ATestOfAnInnerClass_IsFound()
    {
        Assert.True(new KnownFlakyTests(["a.dll Shop.PriceTests+Inner Of"], true).Contains("Shop.PriceTests.Inner", "Of"));
    }

    [Fact]
    public async Task TheNewestImageOfTheCommit_Counts()
    {
        var context = Context("abc");
        var list = SavedImageList.For(context.Project.Config.RuntimeConfig.FilePaths);
        await list.AddAsync(Image("owner/repo", "abc", "one", "2026-01-01", "a.dll T Old"));
        await list.AddAsync(Image("owner/repo", "abc", "two", "2026-01-02", "a.dll T New"));
        await list.AddAsync(Image("owner/repo", "def", "three", "2026-01-03", "a.dll T Other"));

        var known = await KnownFlakyTests.LoadAsync(context);

        Assert.Equal((true, false, true, false), (known.WasLookedFor, known.Contains("T", "Old"), known.Contains("T", "New"), known.Contains("T", "Other")));
        Assert.False((await KnownFlakyTests.LoadAsync(Context("nothing"))).WasLookedFor);
    }

    private ProjectContext Context(string commit)
    {
        var config = new TestMapConfig();
        config.RuntimeConfig.FilePaths.TargetFilePath = Path.Combine(_folder.FullName, "targets.yaml");
        return new ProjectContext(new ProjectModel(owner: "Owner", repoName: "Repo", config: config) { Commit = commit });
    }

    private static SavedImage Image(string repository, string commit, string name, string savedAt, string flaky)
    {
        return new SavedImage
        {
            Repository = repository, Commit = commit, Image = name, ImageId = name, SavedAtUtc = savedAt, CheckRuns = 3, Flaky = [flaky]
        };
    }
}
