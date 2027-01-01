using System.Text.RegularExpressions;

namespace TestMap.UnitTests.Configuration;

/// <summary>
/// An image that is built again has to have the same tools, because another Stryker or another .NET
/// gives other mutants and other scores. These tests read the Dockerfiles; they build nothing.
/// </summary>
public sealed class ImageVersionTests
{
    private const string Linux = "validation/linux";
    private const string Windows = "validation/windows";
    private const string AgentBase = "agentic-tools/testmap-dotnet-agent-base";

    [Fact]
    [Trait("Category", "Unit")]
    public void EveryDockerfile_TakesOutsideImagesByDigest()
    {
        foreach (var (path, text) in ReadAllDockerfiles())
        {
            var images = Regex.Matches(text, @"^\s*(?:FROM\s+|COPY\s+--from=)(?<image>\S+)", RegexOptions.Multiline)
                .Select(match => match.Groups["image"].Value)
                // TestMap's own base image, nothing at all, and an earlier part of the same file.
                .Where(image => !image.Contains("dotnet-agent-base", StringComparison.Ordinal) && image is not ("scratch" or "build"))
                .ToList();

            Assert.All(images, image =>
                Assert.True(Regex.IsMatch(image, "@sha256:[0-9a-f]{64}$"), $"{path}: {image} has no digest"));
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void EveryDockerfile_InstallsExactVersions()
    {
        foreach (var (path, text) in ReadAllDockerfiles())
        {
            Assert.False(Regex.IsMatch(text, @"-channel\b", RegexOptions.IgnoreCase), $"{path} installs the newest .NET SDK");
            Assert.False(Regex.IsMatch(text, @"\|\s*(?:ba)?sh\b"), $"{path} runs an install script that has no version");
            Assert.All(
                text.Split('\n').Where(line => line.Contains("tool install -g", StringComparison.Ordinal)),
                line => Assert.Matches(@"--version \d+\.\d+\.\d+", line));
            Assert.All(
                Regex.Matches(text, @"^ARG \w+_VERSION=(?<version>\S+)", RegexOptions.Multiline),
                match => Assert.Matches(@"^\d+\.\d+\.\d+$", match.Groups["version"].Value));
        }
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(Windows)]
    [InlineData(AgentBase)]
    public void DotNetSdks_AreTheOnesOfTheLinuxValidationImage(string other)
    {
        var expected = ReadSdkVersions(Linux);

        Assert.Equal(5, expected.Count);
        Assert.Equal(expected, ReadSdkVersions(other));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void MutationAndCoverageTools_AreTheSameOnLinuxAndWindows()
    {
        var expected = ReadToolVersions(Linux);

        Assert.Equal(
            ["dotnet-coverage", "dotnet-reportgenerator-globaltool", "dotnet-stryker"],
            expected.Select(tool => tool.Split(' ')[0]));
        Assert.Equal(expected, ReadToolVersions(Windows));
    }

    private static List<string> ReadSdkVersions(string image)
    {
        return Regex.Matches(
                ReadDockerfile(image),
                @"(?:dotnet/sdk:|dotnet-install\.(?:sh|ps1) --?version )(?<version>\d+\.\d+\.\d+)",
                RegexOptions.IgnoreCase)
            .Select(match => match.Groups["version"].Value)
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    private static List<string> ReadToolVersions(string image)
    {
        return Regex.Matches(ReadDockerfile(image), @"tool install -g (?<tool>\S+) --version (?<version>\S+)")
            .Select(match => $"{match.Groups["tool"].Value} {match.Groups["version"].Value}")
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    private static string ReadDockerfile(string image)
    {
        return File.ReadAllText(Path.Combine(FindDockerRoot(), Path.Combine(image.Split('/')), "Dockerfile"));
    }

    private static IEnumerable<(string Path, string Text)> ReadAllDockerfiles()
    {
        var root = FindDockerRoot();
        var paths = Directory.GetFiles(root, "Dockerfile", SearchOption.AllDirectories);
        Assert.True(paths.Length >= 8);
        return paths.Select(path => (Path.GetRelativePath(root, path), File.ReadAllText(path)));
    }

    private static string FindDockerRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            // The build copies TestMap/Docker beside the tests, so look for the project itself.
            var candidate = Path.Combine(directory.FullName, "TestMap");
            if (File.Exists(Path.Combine(candidate, "TestMap.csproj"))) return Path.Combine(candidate, "Docker");
        }

        throw new DirectoryNotFoundException("Could not locate TestMap/Docker.");
    }
}
