using System.Formats.Tar;
using System.Text;
using TestMap.CLIOptions;
using TestMap.Models.Configuration;
using TestMap.Services.TestExecution.Images;

namespace TestMap.UnitTests.TestExecution.Images;

public sealed class SavedImageCommandsTests : IDisposable
{
    private const string CommitA = "867ab17d3141bc0e6d696486bd8edb67546c00d1";
    private const string CommitB = "c609cb1d3141bc0e6d696486bd8edb67546c00d1";
    private const string A = $"testmap4/repo/owner/a:{CommitA}-aaaaaaaaaaaa";
    private const string B = $"testmap4/repo/owner/b:{CommitB}-bbbbbbbbbbbb";

    private readonly string _root = Directory.CreateTempSubdirectory("testmap-saved-images-").FullName;
    private readonly FakeDocker _docker = new();
    private readonly StringWriter _output = new();
    private readonly SavedImageList _list;
    private readonly SavedImageCommands _commands;

    public SavedImageCommandsTests()
    {
        _list = new SavedImageList(Path.Combine(_root, "images.yaml"));
        _commands = new SavedImageCommands(_docker, "desktop-linux", _list, _output);
    }

    public void Dispose()
    {
        Directory.Delete(_root, true);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task List_SaysWhichImagesAreReady()
    {
        await SaveAsync(A, B, A.Replace("/a:", "/c:"));
        _docker.Images[B] = "sha256:other";
        _docker.Images.Remove(A.Replace("/a:", "/c:"));
        _docker.Images[A.Replace("/a:", "/d:")] = "sha256:d";
        _docker.Images[A.Replace("/a:", "/e:") + "-unchecked"] = "sha256:e";

        await _commands.ListAsync();

        var text = _output.ToString();
        Assert.Matches(@"owner/a +867ab17d3141 +3 +1 +1\.50 GB +2026-12-29T00:00:00Z +ready", text);
        Assert.Matches("owner/b .*changed since", text);
        Assert.Matches("owner/c .*gone from Docker", text);
        Assert.Matches("owner/d:.*: not in the list", text);
        Assert.Matches("owner/e:.*-unchecked: not checked", text);
        Assert.Contains("3 saved, 3.00 GB", text);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prune_WithoutYes_RemovesNothing()
    {
        await SaveAsync(A);

        Assert.True(await _commands.PruneAsync(null, true, false));

        Assert.Single(_docker.Images);
        Assert.Single(await _list.ReadAsync());
        Assert.Contains("Add --yes", _output.ToString());
        Assert.DoesNotContain(_docker.Commands, x => x.StartsWith("image rm", StringComparison.Ordinal));
    }

    /// <summary>Docker only tells about images with both labels, so nothing else can ever be on the list.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prune_AsksDockerOnlyForTestMapsOwnImages()
    {
        await _commands.PruneAsync(null, true, true);

        Assert.StartsWith(
            "image ls --no-trunc --filter label=testmap.version=4 --filter label=testmap.role=repository-image ",
            Assert.Single(_docker.Commands));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prune_WithoutAChoice_RemovesOnlyWhatNothingUses()
    {
        var older = A[..^12] + "cccccccccccc";
        var earlierName = $"testmap4/repo/owner/a:{CommitA}";
        var unchecked1 = B + "-unchecked";
        await SaveAsync(older, A, B);
        _docker.Images[earlierName] = "sha256:1";
        _docker.Images["<none>:<none>"] = "sha256:2";
        _docker.Images[unchecked1] = "sha256:3";
        _docker.CreatedAtOf[A] = "2026-12-29 20:00:00 +0000 UTC";
        _docker.CreatedAtOf[unchecked1] = "2026-01-01 08:00:00 +0000 UTC";

        Assert.False(await _commands.PruneAsync(null, false, true));

        // The one without a name goes by its id, which this stand-in doesn't know: Docker can refuse, and that is said.
        Assert.Contains("image rm sha256:2", _docker.Commands);
        Assert.Contains("Not removed: sha256:2. No such image", _output.ToString());
        Assert.Equal([A, B, "<none>:<none>"], _docker.Images.Keys.Order(StringComparer.Ordinal).OrderBy(x => x[0] == '<'));
        Assert.Equal([A, B], (await _list.ReadAsync()).Select(x => x.Image));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prune_LeavesAnImageThatARunMayBeMaking()
    {
        _docker.Images[A + "-unchecked"] = "sha256:1";
        _docker.CreatedAt = DateTimeOffset.UtcNow.AddHours(-2).ToString("yyyy-MM-dd HH:mm:ss") + " +0000 UTC";

        Assert.True(await _commands.PruneAsync(null, true, true));

        Assert.Single(_docker.Images);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("Owner/A", false, B)]
    [InlineData(null, true, null)]
    [InlineData("owner/c", false, A + " " + B)]
    public async Task Prune_WithAChoice_RemovesThat(string? repository, bool all, string? left)
    {
        await SaveAsync(A, B);

        Assert.True(await _commands.PruneAsync(repository, all, true));

        Assert.Equal(left?.Split(' ') ?? [], _docker.Images.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(left?.Split(' ') ?? [], (await _list.ReadAsync()).Select(x => x.Image));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prune_ForgetsEntriesWithoutAnImage()
    {
        await SaveAsync(A, B);
        _docker.Images.Remove(A);

        Assert.True(await _commands.PruneAsync(null, false, true));

        Assert.Equal(B, Assert.Single(await _list.ReadAsync()).Image);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task ExportAndImport_BringTheImageAndWhatIsKnownAboutIt()
    {
        await SaveAsync(A, B);
        var file = Path.Combine(_root, "out", "a.tar");

        await _commands.ExportAsync("OWNER/a", "867ab", file);

        Assert.Contains($"image save --output {file} {A}", _docker.Commands);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _commands.ExportAsync("owner/a", null, file));
        WriteArchive(file, A);
        _docker.Images.Clear();
        _docker.Loads[A] = "sha256:here";
        var other = new SavedImageList(Path.Combine(_root, "other", "images.yaml"));

        await new SavedImageCommands(_docker, "desktop-linux", other, _output).ImportAsync(file);

        var expected = (await _list.ReadAsync())[0] with { ImageId = "sha256:here" };
        var imported = Assert.Single(await other.ReadAsync());
        Assert.Equal(SavedImageList.Write([expected]), SavedImageList.Write([imported]));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Export_OfAnImageThatIsNotTheCheckedOne_IsRefused()
    {
        await SaveAsync(A);
        _docker.Images[A] = "sha256:other";

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _commands.ExportAsync("owner/a", null, Path.Combine(_root, "a.tar")));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _commands.ExportAsync("owner/b", null, Path.Combine(_root, "a.tar")));
    }

    /// <summary>docker load takes every name in the file, also one that replaces the shared image.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(A, A + "," + FakeDocker.SharedImage)]
    [InlineData(A, B)]
    [InlineData(A, "")]
    [InlineData(FakeDocker.SharedImage, FakeDocker.SharedImage)]
    public async Task Import_OfAnythingButTheOneImage_LoadsNothing(string entry, string names)
    {
        var file = Path.Combine(_root, "a.tar");
        File.WriteAllText(file + ".yaml", SavedImageList.Write([Entry(entry)]));
        WriteArchive(file, names.Split(',', StringSplitOptions.RemoveEmptyEntries));

        await Assert.ThrowsAsync<InvalidDataException>(() => _commands.ImportAsync(file));

        Assert.Empty(_docker.Calls);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task List_WrittenByManyAtOnce_KeepsEveryEntry()
    {
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() =>
            new SavedImageList(_list.Path).AddAsync(Entry(A.Replace("/a:", $"/a{i}:"))))));

        Assert.Equal(20, (await _list.ReadAsync()).Count);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("schema_version: 2\nimages: []\n")]
    [InlineData("images: [")]
    public void Read_OfAListItDoesNotKnow_Refuses(string yaml)
    {
        Assert.Throws<InvalidDataException>(() => SavedImageList.Read(yaml));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("list", 0)]
    [InlineData("prune --all --yes", 0)]
    [InlineData("export --repository owner/none --output x.tar", 1)]
    [InlineData("export", 1)]
    [InlineData("import --input none.tar", 1)]
    public async Task TheCommands_RunWithTheConfigsTargetsAndDocker(string arguments, int exitCode)
    {
        await SaveAsync(A);
        var config = new TestMapConfig();
        config.RuntimeConfig.Docker.DefaultContext = "desktop-linux";
        config.RuntimeConfig.FilePaths.TargetFilePath = Path.Combine(_root, "targets.yaml");

        var command = ImagesCommand.Create(
            path => path == "my.json" ? config : throw new FileNotFoundException(path), () => _docker);

        Assert.Equal(exitCode, await command.Parse($"{arguments} --config my.json").InvokeAsync());
        Assert.Equal(arguments.StartsWith("prune", StringComparison.Ordinal) ? 0 : 1, (await _list.ReadAsync()).Count);
        Assert.Equal(1, await command.Parse("list").InvokeAsync());
    }

    private async Task SaveAsync(params string[] names)
    {
        foreach (var name in names)
        {
            _docker.Images[name] = $"sha256:{name.GetHashCode():x}";
            await _list.AddAsync(Entry(name) with { ImageId = _docker.Images[name] });
        }
    }

    private static SavedImage Entry(string name)
    {
        var parts = name.Split(':');
        return new SavedImage
        {
            Repository = parts[0].Replace("testmap4/repo/", ""),
            Commit = parts[1].Split('-')[0],
            Image = name,
            Sdks = ["8.0.428"],
            SavedAtUtc = "2026-12-29T00:00:00Z",
            SizeBytes = 1_500_000_000,
            Tests = 3,
            TestMethods = 2,
            Flaky = ["a.dll N.C.T"]
        };
    }

    /// <summary>The two files of a <c>docker save</c> archive that name its images.</summary>
    private static void WriteArchive(string path, params string[] names)
    {
        using var file = File.Create(path);
        using var archive = new TarWriter(file);
        Add("manifest.json", $"[{string.Join(",", names.Take(1).Select(x => $"{{\"RepoTags\":[\"{x}\"]}}"))}]");
        Add("index.json", $"{{\"manifests\":[{string.Join(",", names.Select(x =>
            $"{{\"annotations\":{{\"io.containerd.image.name\":\"docker.io/{x}\"}}}}"))}]}}");

        void Add(string name, string text)
        {
            archive.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name)
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text))
            });
        }
    }
}
