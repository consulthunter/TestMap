using System.Formats.Tar;
using System.Text;
using System.Text.Json.Nodes;
using TestMap.CLIOptions;
using TestMap.Models.Configuration;
using TestMap.Services.TestExecution.Collection;
using TestMap.Services.TestExecution.Images;

namespace TestMap.UnitTests.TestExecution.Images;

public sealed partial class SavedImageCommandsTests : IDisposable
{
    private const string CommitA = "867ab17d3141bc0e6d696486bd8edb67546c00d1";
    private const string CommitB = "c609cb1d3141bc0e6d696486bd8edb67546c00d1";
    private const string A = $"testmap4/repo/owner/a:{CommitA}-aaaaaaaaaaaa";
    private const string B = $"testmap4/repo/owner/b:{CommitB}-bbbbbbbbbbbb";

    private readonly string _root = Directory.CreateTempSubdirectory("testmap-saved-images-").FullName;
    private readonly FakeDocker _docker = new();
    private readonly StringWriter _output = new();
    private readonly SavedImageList _list;
    private readonly CollectedDatabaseFolder _databases;
    private readonly SavedImageCommands _commands;

    public SavedImageCommandsTests()
    {
        _list = new SavedImageList(Path.Combine(_root, "images.yaml"));
        _databases = new CollectedDatabaseFolder(Path.Combine(_root, "databases"));
        _commands = new SavedImageCommands(_docker, "desktop-linux", _list, _databases, _output);
    }

    public void Dispose()
    {
        foreach (var file in Directory.GetFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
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
        _docker.Images["mine:1"] = "sha256:f";

        await _commands.ListAsync();

        var text = _output.ToString();
        Assert.Matches(@"owner/a +867ab17d3141 +aaaaaaaaaaaa +3 +1 +1\.50 GB +2026-12-29T00:00:00Z +ready", text);
        Assert.Matches("owner/b .*changed since", text);
        Assert.Matches("owner/c .*gone from Docker", text);
        Assert.Matches("owner/d:.*: not in the list", text);
        Assert.Matches("owner/e:.*-unchecked: not checked", text);
        Assert.Contains("mine:1: its name isn't one of TestMap's", text);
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

    /// <summary>
    /// Docker gives an image the labels of the one it is built on. So they don't make it TestMap's, and neither does a
    /// copy under another name or one without any.
    /// </summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Prune_LeavesImagesWithoutANameOfTestMaps(bool all)
    {
        string[] foreign =
        [
            "<none>:<none>", "someone/derived:1", "testmap4/agent-codex:latest", "testmap4/validation-sdk-all:latest",
            $"testmap4/repo/owner/a:{CommitA}-aaaaaaaaaaaa-mine", $"registry.example/{A}"
        ];
        foreach (var name in foreign) _docker.Images[name] = "sha256:" + name.Length;

        Assert.True(await _commands.PruneAsync(null, all, true));

        Assert.Equal(foreign, _docker.Images.Keys);
        Assert.DoesNotContain(_docker.Commands, x => x.StartsWith("image rm", StringComparison.Ordinal));
        Assert.Contains("someone/derived:1: stays, its name isn't one of TestMap's", _output.ToString());
        Assert.Contains($"sha256:{foreign[0].Length}: stays, it has no name", _output.ToString());
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("mine:1", "sha256:1", "sha256:1", false)]
    [InlineData(A, "sha256:1", "sha256:2", false)]
    [InlineData(A, "sha256:1", "sha256:1", true)]
    public async Task Remove_NeedsTheNameAndTheId(string name, string id, string idNow, bool removed)
    {
        _docker.Images[name] = idNow;

        var problem = await new RepositoryImagesInDocker(_docker, "desktop-linux").RemoveAsync(name, id);

        Assert.Equal((removed, removed), (problem == null, _docker.Images.Count == 0));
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
        _docker.Images[unchecked1] = "sha256:3";
        await _list.AddAsync((await _list.ReadAsync()).Single(x => x.Image == A) with { SavedAtUtc = "2026-12-29T20:00:00Z" });

        Assert.True(await _commands.PruneAsync(null, false, true));

        Assert.Equal([earlierName, A, B], _docker.Images.Keys.Order(StringComparer.Ordinal));
        Assert.Equal([A, B], (await _list.ReadAsync()).Select(x => x.Image));
        Assert.Contains($"{earlierName}: stays, from an earlier TestMap 4", _output.ToString());

        Assert.True(await _commands.PruneAsync("owner/a", false, true));
        Assert.Equal([B], _docker.Images.Keys);
    }

    /// <summary>The layers with tools share the fate of the image under them, and go before it.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task ListAndPrune_TakeALayerWithItsImage()
    {
        await SaveAsync(A, B);
        var alone = A.Replace("/a:", "/gone:") + "-mutation";
        foreach (var name in new[] { A + "-coverage", A + "-mutation", B + "-coverage", alone }) _docker.Images[name] = "sha256:" + name.Length;

        await _commands.ListAsync();
        Assert.DoesNotContain(A + "-coverage", _output.ToString());
        Assert.Contains($"{alone}: tools on top of a repository's image", _output.ToString());

        Assert.True(await _commands.PruneAsync("owner/a", false, true));
        Assert.Equal([B, B + "-coverage", alone], _docker.Images.Keys.Order(StringComparer.Ordinal));
        var removed = _docker.Commands.Where(x => x.StartsWith("image rm ", StringComparison.Ordinal)).ToList();
        Assert.Equal($"image rm {A}", removed[^1]);

        Assert.True(await _commands.PruneAsync(null, false, true));
        Assert.Equal([B, B + "-coverage"], _docker.Images.Keys.Order(StringComparer.Ordinal));
    }

    /// <summary>An image that isn't in this list is as old as its name, and of two equally old ones both stay.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prune_OfTwoImagesOfOneCommit_TakesOnlyTheOneThatWasSavedEarlier()
    {
        var other = A[..^12] + "cccccccccccc";
        _docker.Images[A] = "sha256:1";
        _docker.Images[other] = "sha256:2";
        Assert.True(await _commands.PruneAsync(null, false, true));
        Assert.Equal(2, _docker.Images.Count);

        _docker.NamedAt[A] = DateTimeOffset.UtcNow;
        Assert.True(await _commands.PruneAsync(null, false, true));
        Assert.Equal([A], _docker.Images.Keys);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prune_WhenDockerRefuses_SaysSo()
    {
        await SaveAsync(A);
        _docker.Refuses = "a container is using it";

        Assert.False(await _commands.PruneAsync(null, true, true));

        Assert.Contains($"Not removed: {A}. a container is using it", _output.ToString());
        Assert.Single(await _list.ReadAsync());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prune_LeavesAnImageThatARunMayBeMaking()
    {
        _docker.Images[A + "-unchecked"] = "sha256:1";
        _docker.NamedAt[A + "-unchecked"] = DateTimeOffset.UtcNow.AddHours(-2);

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

        await _commands.ExportAsync("OWNER/a", "867ab", null, file);

        Assert.Contains($"image save --output {file} {A}", _docker.Commands);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _commands.ExportAsync("owner/a", null, null, file));
        var id = Archive().Write(file);
        File.WriteAllText(file + ".yaml", File.ReadAllText(file + ".yaml").Replace(_docker.Images[A], id));
        _docker.Images.Clear();
        var other = new SavedImageList(Path.Combine(_root, "other", "images.yaml"));

        await new SavedImageCommands(_docker, "desktop-linux", other, _databases, _output).ImportAsync(file);

        var expected = (await _list.ReadAsync())[0] with { ImageId = id };
        var imported = Assert.Single(await other.ReadAsync());
        Assert.Equal(SavedImageList.Write([expected]), SavedImageList.Write([imported]));
        Assert.Equal([A], _docker.Images.Keys);
        // Docker got the checked copy, which is gone now.
        Assert.DoesNotContain(_docker.Commands, x => x == $"image load --input {file}");
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Export_OfTwoImagesOfOneCommit_NeedsTheFingerprint()
    {
        await SaveAsync(A, A[..^12] + "cccccccccccc");
        var file = Path.Combine(_root, "a.tar");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => _commands.ExportAsync("owner/a", "867ab", null, file));
        await _commands.ExportAsync("owner/a", null, "ccc", file);

        Assert.Contains("--fingerprint: 867ab17d3141 aaaaaaaaaaaa, 867ab17d3141 cccccccccccc.", error.Message);
        Assert.EndsWith("-cccccccccccc", _docker.Commands[^1]);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Export_OfAnImageThatIsNotTheCheckedOne_IsRefused()
    {
        await SaveAsync(A);
        _docker.Images[A] = "sha256:other";

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _commands.ExportAsync("owner/a", null, null, Path.Combine(_root, "a.tar")));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _commands.ExportAsync("owner/b", null, null, Path.Combine(_root, "a.tar")));
    }

    /// <summary>
    /// <c>docker load</c> takes every name that it finds, also one that replaces the shared image. The first two are the
    /// files that got one past an earlier check.
    /// </summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("a name under the other annotation")]
    [InlineData("a second index behind a path that leads to it")]
    [InlineData("a second index")]
    [InlineData("a path that isn't plain")]
    [InlineData("a second name")]
    [InlineData("another name")]
    [InlineData("another tag")]
    [InlineData("a second tag")]
    [InlineData("a second image by tag")]
    [InlineData("a name in the old file")]
    [InlineData("a name further in")]
    [InlineData("a second image further in")]
    [InlineData("a link")]
    [InlineData("an unknown file")]
    [InlineData("a changed part")]
    [InlineData("a missing part")]
    [InlineData("a part of something else")]
    [InlineData("no labels")]
    [InlineData("no index")]
    public async Task Import_OfAnythingButTheOneImage_LoadsNothing(string what)
    {
        const string shared = "docker.io/" + FakeDocker.SharedImage;
        const string containerd = "io.containerd.image.name", oci = "org.opencontainers.image.ref.name";
        var archive = what == "no labels" ? new SavedArchive(A) : Archive(what == "another name" ? B : A);
        var second = new JsonObject { ["manifests"] = new JsonArray(archive.Named(containerd, shared)) };
        byte[] secondIndex = Encoding.UTF8.GetBytes(second.ToJsonString());
        var images = archive.Inner["manifests"]!.AsArray();
        switch (what)
        {
            case "a name under the other annotation":
                archive.Index["manifests"]!.AsArray().Add(archive.Named(oci, shared));
                break;
            case "a second index behind a path that leads to it":
                archive.Extra.Add(SavedArchive.FileEntry("blobs/../index.json", secondIndex));
                break;
            case "a second index":
                archive.Extra.Add(SavedArchive.FileEntry("index.json", secondIndex));
                break;
            case "a path that isn't plain":
                archive.Extra.Add(SavedArchive.FileEntry("./index.json", secondIndex));
                break;
            case "a second name":
                archive.Index["manifests"]!.AsArray().Add(archive.Named(containerd, shared));
                break;
            case "another tag":
                archive.Tags[0]!["RepoTags"] = new JsonArray(FakeDocker.SharedImage);
                break;
            case "a second tag":
                archive.Tags[0]!["RepoTags"]!.AsArray().Add(FakeDocker.SharedImage);
                break;
            case "a second image by tag":
                archive.Tags.Add(archive.Tags[0]!.DeepClone());
                break;
            case "a name in the old file":
                archive.Extra.Add(SavedArchive.FileEntry(
                    "repositories", "{\"testmap4/validation-sdk-all\":{\"latest\":\"x\"}}"u8.ToArray()));
                break;
            case "a name further in":
                images[0]!["annotations"] = new JsonObject { [containerd] = shared };
                break;
            case "a second image further in":
                images[1]!.AsObject().Remove("annotations");
                break;
            case "a link":
                archive.Extra.Add(new PaxTarEntry(TarEntryType.SymbolicLink, "repositories") { LinkName = "index.json" });
                break;
            case "an unknown file":
                archive.Extra.Add(SavedArchive.FileEntry("layer.tar", []));
                break;
            case "a changed part":
                archive.Blobs[archive.Blobs.Keys.First()] = "another layer"u8.ToArray();
                break;
            case "a missing part":
                archive.Blobs.Remove(archive.Blobs.Keys.First());
                break;
            case "a part of something else":
                archive.AddBlob("nobody asked for this");
                break;
        }

        var file = Path.Combine(_root, "a.tar");
        var id = archive.Write(file);
        if (what == "no index") File.WriteAllBytes(file, new byte[1024]);
        File.WriteAllText(file + ".yaml", SavedImageList.Write([Entry(A) with { ImageId = id }]));

        await Assert.ThrowsAsync<InvalidDataException>(() => _commands.ImportAsync(file));

        Assert.Empty(_docker.Calls);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(FakeDocker.SharedImage, "owner/a")]
    [InlineData(A, "owner/b")]
    [InlineData(A, "owner/a")]
    public async Task Import_WithAnEntryThatDoesNotFit_LoadsNothing(string image, string repository)
    {
        var file = Path.Combine(_root, "a.tar");
        Archive(image).Write(file);
        // The last case is right in all but the id.
        var entry = Entry(A) with { Image = image, Repository = repository, ImageId = "sha256:other" };
        File.WriteAllText(file + ".yaml", SavedImageList.Write([entry]));

        await Assert.ThrowsAsync<InvalidDataException>(() => _commands.ImportAsync(file));

        Assert.Empty(_docker.Calls);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Import_NeverReplacesAnImage()
    {
        var file = ExportedFile(out _);
        _docker.Images[A] = "sha256:mine";

        await Assert.ThrowsAsync<InvalidOperationException>(() => _commands.ImportAsync(file));

        Assert.Equal("sha256:mine", _docker.Images[A]);
        Assert.DoesNotContain(_docker.Commands, x => x.StartsWith("image load", StringComparison.Ordinal));
    }

    /// <summary>Docker names an image by its index or by its config, depending on how it stores images.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Import_WhenDockerGivesAnotherId_SaysSoOnlyIfItIsTheSameImage(bool isSame)
    {
        var file = ExportedFile(out var config);
        _docker.LoadedId = isSame ? config : "sha256:other";

        if (!isSame)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => _commands.ImportAsync(file));
            Assert.Empty(await _list.ReadAsync());
            return;
        }

        await _commands.ImportAsync(file);
        Assert.Equal(config, Assert.Single(await _list.ReadAsync()).ImageId);
        Assert.Contains("gives it another id", _output.ToString());
    }

    private string ExportedFile(out string configId)
    {
        var file = Path.Combine(_root, "a.tar");
        var archive = Archive();
        configId = archive.ConfigId;
        File.WriteAllText(file + ".yaml", SavedImageList.Write([Entry(A) with { ImageId = archive.Write(file) }]));
        return file;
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
    [InlineData("schema_version: 1\nimages:\n-\n")]
    [InlineData("schema_version: 1\nimages:\n- repository: a/b\n  image:\n")]
    [InlineData("schema_version: 1\nimages:\n- repository: a/b\n  commit: c\n  image: i\n")]
    public void Read_OfAListItDoesNotKnow_Refuses(string yaml)
    {
        Assert.Contains("list of saved images", Assert.Throws<InvalidDataException>(() => SavedImageList.Read(yaml)).Message);
    }

    /// <summary>None found isn't the same as nobody looked, as for an entry that is older than the list.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task List_WithoutCheckRuns_ShowsNoNumberOfFlakyTests()
    {
        await _list.AddAsync(Entry(A.Replace("/a:", "/g:")) with { Repository = "owner/g", Flaky = [] });
        await _list.AddAsync(Entry(A.Replace("/a:", "/h:")) with { Repository = "owner/h", Flaky = [], CheckRuns = 0 });

        await _commands.ListAsync();

        var text = _output.ToString();
        Assert.Matches(@"owner/g +867ab17d3141 +aaaaaaaaaaaa +3 +0 ", text);
        Assert.Matches(@"owner/h +867ab17d3141 +aaaaaaaaaaaa +3 +- ", text);
    }

    /// <summary>Someone took the tests out by hand, or only their names.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("  flaky:\n", 0)]
    [InlineData("  flaky:\n  -\n  - a.dll N.C T\n", 1)]
    public async Task List_WithAnEmptyFlakyEntry_StillWorks(string flaky, int expected)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_list.Path)!);
        File.WriteAllText(_list.Path,
            $"schema_version: 1\nimages:\n- repository: owner/a\n  commit: {CommitA}\n  image: {A}\n  image_id: i\n{flaky}  check_runs: 3\n");

        await _commands.ListAsync();

        Assert.Matches($"owner/a +867ab17d3141 +aaaaaaaaaaaa +0 +{expected} ", _output.ToString());
    }

    /// <summary>A name can have any argument in it, and has to come back as it was to be compared.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Read_GivesTheNamesOfTestsAsTheyWere()
    {
        List<string> names =
        [
            "a.dll N.C T(a: \"x\ty\r\nz\")", "a.dll T(\"\u0085x\u2028\u2029\")", "a.dll T(\"a\nb\")", "a.dll T\t",
            "a.dll T(\"\u0001\u00a0\ufeff\")", "a.dll T: #x '", "a.dll T(\"  two  \\u0000\")", "a.dll T(\"é😀\")",
            $"a.dll {new string('q', 300)}  {new string('z', 300)}"
        ];

        var read = SavedImageList.Read(SavedImageList.Write([Entry(A) with { Flaky = names }]));

        Assert.Equal(names, Assert.Single(read).Flaky);
    }

    /// <summary>
    /// On Windows, a file can't be replaced while someone reads it, and can't be read while someone writes it. Both take
    /// only a moment, so the list waits for them.
    /// </summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(FileShare.Read)]
    [InlineData(FileShare.None)]
    public async Task List_WhileAnotherHasTheFile_Waits(FileShare share)
    {
        await _list.AddAsync(Entry(A));
        var other = new FileStream(_list.Path, FileMode.Open, FileAccess.Read, share);

        var change = Task.Run(() => _list.AddAsync(Entry(B)));
        var read = Task.Run(() => _list.ReadAsync());
        await Task.Delay(300);
        await other.DisposeAsync();

        await change;
        Assert.NotEmpty(await read);
        Assert.Equal(2, (await _list.ReadAsync()).Count);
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

    private static SavedArchive Archive(string name = A)
    {
        return new SavedArchive(name, "testmap.version=4", "testmap.role=repository-image", "testmap.tools=stryker 1");
    }

    private static SavedImage Entry(string name)
    {
        var parts = name.Split(':');
        return new SavedImage
        {
            Repository = parts[0].Replace("testmap4/repo/", ""),
            Commit = parts[1].Split('-')[0],
            Image = name,
            ImageId = "sha256:1",
            Sdks = ["8.0.428"],
            SavedAtUtc = "2026-12-29T00:00:00Z",
            SizeBytes = 1_500_000_000,
            Tests = 3,
            TestMethods = 2,
            Flaky = ["a.dll N.C.T"],
            CheckRuns = 3
        };
    }
}
