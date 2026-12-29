using System.Formats.Tar;
using LibGit2Sharp;
using TestMap.Services.TestExecution.Images;

namespace TestMap.UnitTests.TestExecution.Images;

public sealed class RepositorySourceArchiveTests : IDisposable
{
    private readonly TemporaryGitRepository _repository = new();
    private readonly string _archive = Path.GetTempFileName();

    public void Dispose()
    {
        _repository.Dispose();
        File.Delete(_archive);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Write_TakesOnlyWhatIsInTheCommit()
    {
        _repository.Write("A.sln", "committed");
        _repository.Write("src/A.cs", "class A;");
        _repository.Write("coverage/old.trx", "old result");
        _repository.Write("src/coverage/B.cs", "class B;");
        var commit = _repository.Commit("A.sln", "src/A.cs", "coverage/old.trx", "src/coverage/B.cs");
        _repository.Write("A.sln", "changed later");
        _repository.Write(".env", "KEY=secret");
        _repository.Write("src/bin/out.dll", "output");

        Assert.False(RepositorySourceArchive.Write(_repository.Directory, commit, ["A.sln"], _archive));

        var entries = Read();
        Assert.Equal(["A.sln", "src/A.cs", "src/coverage/B.cs"], entries.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("committed", entries["A.sln"]);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("""<PackageReference Include="Nerdbank.GitVersioning" />""", true)]
    [InlineData("""<PackageReference Include="GitVersion.MsBuild" />""", true)]
    [InlineData("""<PackageReference Include="minver" />""", true)]
    [InlineData("""<PackageReference Include="MinVerification" />""", false)]
    [InlineData("""<PackageReference Include="xunit" />""", false)]
    public void Write_AddsGitOnlyForAVersionTool_AndNeverItsConfig(string package, bool expected)
    {
        _repository.Write("A.sln", "x");
        _repository.Write("Directory.Build.props", package);
        var commit = _repository.Commit("A.sln", "Directory.Build.props");
        File.AppendAllText(
            Path.Combine(_repository.Directory, ".git", "config"),
            "[remote \"origin\"]\n\turl = https://user:secret@example.com/a.git\n");
        _repository.Write(".git/hooks/pre-commit", "secret");
        _repository.Write(".git/FETCH_HEAD", "secret");

        Assert.Equal(expected, RepositorySourceArchive.NeedsGit(_repository.Directory, commit));
        Assert.Equal(expected, RepositorySourceArchive.Write(_repository.Directory, commit, ["A.sln"], _archive));

        var entries = Read();
        Assert.Equal(expected, entries.ContainsKey(".git/HEAD"));
        Assert.Equal(expected, entries.Keys.Any(x => x.StartsWith(".git/objects/", StringComparison.Ordinal)));
        Assert.DoesNotContain(entries.Values, x => x.Contains("secret", StringComparison.Ordinal));
        Assert.DoesNotContain(entries.Keys, x => x.Contains("hooks", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void NeedsGit_WithoutThatCommit_IsFalse()
    {
        Assert.False(RepositorySourceArchive.NeedsGit(_repository.Directory, new string('a', 40)));
        Assert.False(RepositorySourceArchive.NeedsGit(Path.Combine(_repository.Directory, "none"), new string('a', 40)));
    }

    /// <summary>
    /// Docker reuses the restore and the build only when the archive is the same, also in a later run of TestMap.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Write_GivesTheSameBytesEachTime_AndNothingOfItsProcess()
    {
        var longPath = $"src/{new string('f', 60)}/{new string('g', 60)}/Größe.cs";
        _repository.Write("A.sln", "x");
        _repository.Write(longPath, "class A;");
        var commit = _repository.Commit("A.sln", longPath);
        RepositorySourceArchive.Write(_repository.Directory, commit, ["A.sln"], _archive);
        var first = await File.ReadAllBytesAsync(_archive);

        await Task.Delay(1100); // the format counts in seconds
        RepositorySourceArchive.Write(_repository.Directory, commit, ["A.sln"], _archive);

        Assert.Equal(first, await File.ReadAllBytesAsync(_archive));
        Assert.DoesNotContain("PaxHeaders", System.Text.Encoding.Latin1.GetString(first));
        Assert.Equal("class A;", Read()[longPath]);
    }

    /// <summary>What goes in has to be a repository that git itself can open.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Write_WithGit_GivesAWorkingRepository()
    {
        _repository.Write("A.sln", "x");
        _repository.Write("A.csproj", "\"MinVer\"");
        var commit = _repository.Commit("A.sln", "A.csproj");
        RepositorySourceArchive.Write(_repository.Directory, commit, ["A.sln"], _archive);

        var target = Directory.CreateTempSubdirectory("testmap-image-unpacked-").FullName;
        TarFile.ExtractToDirectory(_archive, target, false);
        using (var unpacked = new Repository(target))
        {
            Assert.Equal(commit, unpacked.Head.Tip.Sha);
        }

        foreach (var file in Directory.GetFiles(target, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(target, true);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Write_WithHistoryInAnotherFolder_IsRefused()
    {
        _repository.Write("A.sln", "x");
        _repository.Write("A.csproj", "\"MinVer\"");
        var commit = _repository.Commit("A.sln", "A.csproj");
        _repository.Write(".git/objects/info/alternates", "");

        AssertRefused(commit, "A.sln");
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("B.sln")]
    [InlineData("src")]
    public void Write_WithoutTheSolutionInTheCommit_IsRefused(string solution)
    {
        _repository.Write("src/A.cs", "x");
        AssertRefused(_repository.Commit("src/A.cs"), solution);
    }

    private void AssertRefused(string commit, string solution)
    {
        var error = Assert.Throws<RepositoryImageException>(() =>
            RepositorySourceArchive.Write(_repository.Directory, commit, [solution], _archive));
        Assert.Equal(ImagePhase.Source, error.Phase);
    }

    private Dictionary<string, string> Read()
    {
        using var file = File.OpenRead(_archive);
        using var reader = new TarReader(file);
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.GetNextEntry() is { } entry)
        {
            if (entry.EntryType != TarEntryType.RegularFile) continue;
            using var text = new StreamReader(entry.DataStream ?? Stream.Null);
            entries.Add(entry.Name, text.ReadToEnd());
        }

        return entries;
    }
}
