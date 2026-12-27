using System.Text;
using TestMap.Services.StaticAnalysis;

namespace TestMap.UnitTests.StaticAnalysis;

/// <summary>
/// A repository may ask for a .NET SDK that isn't on this machine. No SDK is needed here: a scripted
/// lookup says what .NET would find.
/// </summary>
public sealed class GlobalJsonSdkPinsTests : IDisposable
{
    private const string AsksForSdk8 = """{ "sdk": { "version": "8.0.100", "rollForward": "disable" } }""";

    private readonly string _root = Directory.CreateTempSubdirectory("testmap-sdk-pins-").FullName;
    private readonly List<string> _lookups = [];

    [Fact]
    [Trait("Category", "Unit")]
    public async Task FindUnusableAsync_WhenTheSdkIsMissing_ReportsWhatWasAskedForAndUsed()
    {
        var globalJson = Write("global.json", AsksForSdk8);
        var solution = Write("src/All.sln", "");

        var pin = Assert.Single(await Pins(missingIn: _root).FindUnusableAsync(solution, CancellationToken.None));

        Assert.Equal(new IgnoredSdkPin(globalJson, "8.0.100 (rollForward: disable)", "10.0.405"), pin);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task FindUnusableAsync_WhenTheSdkIsInstalled_FindsNothing()
    {
        Write("global.json", AsksForSdk8);

        Assert.Empty(await Pins().FindUnusableAsync(Write("All.sln", ""), CancellationToken.None));
    }

    /// <summary>Most repositories pin nothing, and for them nothing may be started or changed.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(null)]
    [InlineData("""{ "msbuild-sdks": { "Microsoft.Build.NoTargets": "3.7.56" } }""")]
    [InlineData("""{ "sdk": { "allowPrerelease": true } }""")]
    [InlineData("not json")]
    public async Task FindUnusableAsync_WithoutAnSdkVersion_AsksNobody(string? globalJson)
    {
        if (globalJson != null) Write("global.json", globalJson);

        Assert.Empty(await Pins(missingIn: _root).FindUnusableAsync(Write("All.sln", ""), CancellationToken.None));
        Assert.Empty(_lookups);
    }

    /// <summary>The nearest file wins, as in .NET. Below a solution, any project may have its own.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task FindUnusableAsync_LooksAboveAProjectAndAlsoBelowASolution()
    {
        Write("global.json", AsksForSdk8);
        var near = Write("src/global.json", AsksForSdk8);
        var below = Write("src/samples/global.json", AsksForSdk8);
        var pins = Pins(missingIn: _root);

        var forProject = await pins.FindUnusableAsync(Write("src/Lib/Lib.csproj", ""), CancellationToken.None);
        var forSolution = await pins.FindUnusableAsync(Write("src/All.slnx", ""), CancellationToken.None);

        Assert.Equal([near], forProject.Select(pin => pin.GlobalJsonPath));
        Assert.Equal([near, below], forSolution.Select(pin => pin.GlobalJsonPath));
        Assert.Equal(2, pins.Ignored.Count);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task FindUnusableAsync_ChecksAFileOnce()
    {
        Write("global.json", AsksForSdk8);
        var solution = Write("All.sln", "");
        var pins = Pins(missingIn: _root);

        await pins.FindUnusableAsync(solution, CancellationToken.None);
        var lookups = _lookups.Count;
        await pins.FindUnusableAsync(solution, CancellationToken.None);

        Assert.Equal(lookups, _lookups.Count);
    }

    /// <summary>The workspace belongs to a pinned commit, so the file has to come back byte for byte.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Suspend_TakesOutOnlyTheSdk_AndGivesTheExactFileBack()
    {
        var path = Write("global.json", "");
        var original = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(
            "// comment\r\n{ \"sdk\": { \"version\": \"8.0.100\" },\r\n  \"msbuild-sdks\": { \"My.Sdk\": \"1.2.3\" }, }\r\n")).ToArray();
        File.WriteAllBytes(path, original);
        var written = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, written);

        using (GlobalJsonSdkPins.Suspend([new IgnoredSdkPin(path, "8.0.100", "10.0.405")]))
            Assert.Equal("""{"msbuild-sdks":{"My.Sdk":"1.2.3"}}""", File.ReadAllText(path));

        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Equal(written, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Suspend_WhenOneFileCannotBeRead_GivesTheOthersBack()
    {
        var path = Write("global.json", AsksForSdk8);

        Assert.ThrowsAny<IOException>(() => GlobalJsonSdkPins.Suspend(
        [
            new IgnoredSdkPin(path, "8.0.100", "10.0.405"),
            new IgnoredSdkPin(Path.Combine(_root, "gone.json"), "8.0.100", "10.0.405")
        ]));

        Assert.Equal(AsksForSdk8, File.ReadAllText(path));
    }

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
    }

    private GlobalJsonSdkPins Pins(string? missingIn = null)
    {
        return new GlobalJsonSdkPins((directory, _) =>
        {
            _lookups.Add(directory);
            var missing = missingIn != null && directory.StartsWith(missingIn, StringComparison.Ordinal);
            return Task.FromResult(missing ? null : "10.0.405");
        });
    }

    private string Write(string relativePath, string content)
    {
        var path = Path.Combine(_root, Path.Combine(relativePath.Split('/')));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }
}
