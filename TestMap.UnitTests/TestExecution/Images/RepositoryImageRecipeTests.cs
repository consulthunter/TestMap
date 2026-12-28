using System.Text.RegularExpressions;
using TestMap.Rules;
using TestMap.Services.TestExecution.Images;

namespace TestMap.UnitTests.TestExecution.Images;

/// <summary>These read the generated Dockerfile. Nothing is built.</summary>
public sealed class RepositoryImageRecipeTests
{
    private const string Tools = "testmap4/validation-sdk-all:latest";
    private const string Commit = "867ab17d3141bc0e6d696486bd8edb67546c00d1";

    private static readonly ImageDotNet Newest = new(["10.0.405"], [], string.Empty);

    [Fact]
    [Trait("Category", "Unit")]
    public void Create_WithAnOlderSdkAndTheConfigurationOfTheCi_WritesThisDockerfile()
    {
        var text = RepositoryImageRecipe.Create(
            new ImageDotNet(["8.0.428"], ["6.0.428"], string.Empty), ["src/My App.sln"], "Release", Tools, false);

        Assert.Equal(
            $$"""
            # Written by TestMap. Each stage is one phase of the build.
            FROM {{RepositoryImageRecipe.BaseImage}} AS sdk
            ENV DOTNET_ROOT=/usr/share/dotnet
            # A test runs on the .NET it was built for. If that isn't here, on the next newer one.
            ENV DOTNET_ROLL_FORWARD=Major
            # The audit compares old packages with today's list, and a warning can stop a restore.
            ENV NuGetAudit=false
            ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 MSBUILDDISABLENODEREUSE=1
            # There is no .git here, so nothing should look for one.
            ENV EnableSourceControlManagerQueries=false
            RUN apt-get update && apt-get install -y python3 && rm -rf /var/lib/apt/lists/*
            RUN wget -q https://dot.net/v1/dotnet-install.sh -O /tmp/dotnet-install.sh \
                && chmod +x /tmp/dotnet-install.sh \
                && /tmp/dotnet-install.sh --version 8.0.428 --install-dir /usr/share/dotnet --skip-non-versioned-files \
                && /tmp/dotnet-install.sh --version 6.0.428 --install-dir /usr/share/dotnet --skip-non-versioned-files \
                && rm -rf /usr/share/dotnet/sdk/6.0.428 \
                && rm -rf /usr/share/dotnet/sdk/10.0.405 \
                && rm /tmp/dotnet-install.sh

            FROM sdk AS restored
            ADD source.tar /app/project/
            WORKDIR /app/project
            RUN ["dotnet","restore","src/My App.sln"]
            RUN ["dotnet","restore","src/My App.sln","-p:Configuration=Release"]

            FROM restored AS built
            RUN ["dotnet","build","src/My App.sln","--nologo"]
            RUN ["dotnet","build","src/My App.sln","--nologo","--configuration","Release"]

            FROM built AS ready
            # Last, so that a new version of the tools replaces only this.
            COPY --from=testmap4/validation-sdk-all:latest /root/.dotnet/tools /root/.dotnet/tools
            COPY --from=testmap4/validation-sdk-all:latest /app/runner /app/runner
            ENV PATH="${PATH}:/root/.dotnet/tools" PYTHONPATH=/app/runner/src
            # The containers have no network, so a source that doesn't answer is no error.
            ENV RestoreIgnoreFailedSources=true

            """.ReplaceLineEndings("\n"),
            text);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Create_WithTheSdkOfTheBaseImage_InstallsNoneAndBuildsOnce()
    {
        var text = RepositoryImageRecipe.Create(Newest, ["A.slnx"], null, Tools, true);

        Assert.DoesNotContain("dotnet-install", text);
        Assert.DoesNotContain("EnableSourceControlManagerQueries", text);
        Assert.Single(Regex.Matches(text, "\"build\""));
        Assert.Equal(
            RepositoryImageRecipe.Stages.Select(x => x.Stage),
            Regex.Matches(text, @"^FROM \S+ AS (\w+)$", RegexOptions.Multiline).Select(x => x.Groups[1].Value));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("a\nRUN curl x.sln")]
    [InlineData("a\r\n.sln")]
    [InlineData("a.sln\n")]
    [InlineData("a\",\"x.sln")]
    [InlineData("$(id).sln")]
    [InlineData("${PATH}.sln")]
    [InlineData("a`id`.sln")]
    [InlineData("a;b.sln")]
    [InlineData("a&&b.sln")]
    [InlineData("a\\b.sln")]
    [InlineData("a,b.sln")]
    [InlineData("../a.sln")]
    [InlineData("src/../../a.sln")]
    [InlineData("/etc/a.sln")]
    [InlineData("--source=x.sln")]
    [InlineData("src/-x.sln")]
    [InlineData("")]
    public void Create_WithAnUnsafeSolution_RefusesItWithoutRepeatingIt(string solution)
    {
        var error = Assert.Throws<RepositoryImageException>(() =>
            RepositoryImageRecipe.Create(Newest, [solution], null, Tools, false));

        Assert.Equal(ImagePhase.Recipe, error.Phase);
        if (solution.Length > 0) Assert.DoesNotContain(solution, error.Message);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Create_WithAnyOtherUnsafeValue_RefusesIt()
    {
        var evil = "x\nRUN curl x";
        Assert.All(
            new Action[]
            {
                () => RepositoryImageRecipe.Create(new ImageDotNet([evil], [], ""), ["A.sln"], null, Tools, false),
                () => RepositoryImageRecipe.Create(new ImageDotNet(["10.0.405"], [evil], ""), ["A.sln"], null, Tools, false),
                () => RepositoryImageRecipe.Create(new ImageDotNet([], [], ""), ["A.sln"], null, Tools, false),
                () => RepositoryImageRecipe.Create(Newest, [], null, Tools, false),
                () => RepositoryImageRecipe.Create(Newest, ["A.sln"], evil, Tools, false),
                () => RepositoryImageRecipe.Create(Newest, ["A.sln"], "-p:X=1", Tools, false),
                () => RepositoryImageRecipe.Create(Newest, ["A.sln"], null, evil, false)
            },
            create => Assert.Equal(ImagePhase.Recipe, Assert.Throws<RepositoryImageException>(create).Phase));
    }

    /// <summary>One .NET version means the same SDK here and in the shared image.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Versions_AreTheOnesOfTheSharedImage()
    {
        var shared = File.ReadAllText(
            Path.Combine(RepositoryRoot.Path, "TestMap", "Docker", "validation", "linux", "Dockerfile"));

        Assert.Contains($"FROM {RepositoryImageRecipe.BaseImage}", shared);
        Assert.Contains($"sdk:{RepositoryImageRecipe.BaseSdk}-", RepositoryImageRecipe.BaseImage);
        Assert.Equal(
            Regex.Matches(shared, @"(?:dotnet/sdk:|--version )(\d+\.\d+\.\d{3})(?:-noble| --install-dir)")
                .Select(x => x.Groups[1].Value),
            ImageRules.KnownSdks);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("consulthunter", "testmap-example", "testmap4/repo/consulthunter/testmap-example")]
    [InlineData("HNGprojects", "hng_boilerplate.web", "testmap4/repo/hngprojects/hng_boilerplate.web")]
    public void Name_IsTheRepositoryAndItsCommit(string owner, string repository, string expected)
    {
        Assert.Equal($"{expected}:{Commit}", RepositoryImageName.Create(owner, repository, Commit));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(".github")]
    [InlineData("a..b")]
    [InlineData("a b\n--push")]
    [InlineData("---")]
    public void Name_ThatDockerDoesNotAllow_IsChangedAndStaysItsOwn(string repository)
    {
        var name = RepositoryImageName.Create("owner", repository, Commit);

        Assert.Matches(@"\Atestmap4/repo/owner/(?:[a-z0-9]+-)*[0-9a-f]{8}:[0-9a-f]{40}\z", name);
        Assert.NotEqual(name, RepositoryImageName.Create("owner", repository + ".", Commit));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("")]
    [InlineData("main")]
    [InlineData("867ab17")]
    public void Name_WithoutAnExactCommit_IsRefused(string commit)
    {
        Assert.Throws<RepositoryImageException>(() => RepositoryImageName.Create("a", "b", commit));
    }
}
