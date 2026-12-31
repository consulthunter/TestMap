using Microsoft.Build.Locator;
using Microsoft.CodeAnalysis;
using TestMap.Models.Code;
using TestMap.Services.ProjectDiscovery;
using TestMap.Services.StaticAnalysis;

namespace TestMap.IntegrationTests.ProjectDiscovery;

/// <summary>
/// Real project files, read by MSBuild. The repository has no package source, so nothing is downloaded, and the compiler
/// doesn't get the framework.
/// </summary>
public sealed class TestProjectIntegrationTests : IDisposable
{
    private const string TestCode = "public class ParserTests { [Theory] public void Reads(int size) { } }";

    private readonly string _root = Directory.CreateTempSubdirectory("testmap-test-projects-").FullName;

    public TestProjectIntegrationTests()
    {
        if (!MSBuildLocator.IsRegistered) MSBuildLocator.RegisterDefaults();
        Write("nuget.config", "<configuration><packageSources><clear /></packageSources></configuration>");
    }

    /// <summary>
    /// Repositories keep their test packages in one file for all test projects. Reading only the project file saw none of
    /// them, and the SDK that global.json asks for may be missing here.
    /// </summary>
    [Theory]
    [Trait("Category", "Integration")]
    [InlineData(null)]
    [InlineData("""{ "sdk": { "version": "1.0.0", "rollForward": "disable" } }""")]
    public async Task AnalyzeAsync_PackageFromAnImportedFile_IsSeen(string? globalJson)
    {
        if (globalJson != null) Write("global.json", globalJson);
        Write("Directory.Build.props", """
            <Project>
              <ItemGroup Condition="$(MSBuildProjectName.EndsWith('Checks'))">
                <PackageReference Include="NUnit" Version="4.2.2" />
                <PackageReference Include="coverlet.collector" Version="6.0.4" />
              </ItemGroup>
            </Project>
            """);
        var project = Write("Parser.Checks/Parser.Checks.csproj", """
            <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>
            """);
        Write("Parser.Checks/ParserTests.cs", TestCode);

        var metadata = await AnalyzeAsync(project);

        Assert.Equal(("msbuild", ""), (metadata.ProjectSource, metadata.ProjectSourceReason));
        Assert.Equal(["NUnit"], metadata.TestFrameworks);
        Assert.Equal(CoverageCollectorType.Coverlet, metadata.CoverageCollector);
        Assert.True(metadata.IsTestProject);
        Assert.StartsWith("It holds tests, such as ParserTests.Reads.", metadata.TestProjectReason);
    }

    /// <summary>A project for several target frameworks, whose framework comes with the helper library that it uses.</summary>
    [Fact]
    [Trait("Category", "Integration")]
    public async Task AnalyzeAsync_FrameworkFromAnotherProject_IsSeen()
    {
        var helper = Write("Helper/Helper.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>netstandard2.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="xunit.core" Version="2.9.3" /></ItemGroup>
            </Project>
            """);
        Write("Helper/Wait.cs", "public static class Wait { }");
        var tests = Write("Tests/Tests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFrameworks>net10.0;net9.0</TargetFrameworks></PropertyGroup>
              <ItemGroup Condition="'$(TargetFramework)' == 'net10.0'">
                <ProjectReference Include="../Helper/Helper.csproj" />
              </ItemGroup>
            </Project>
            """);
        Write("Tests/ParserTests.cs", TestCode);

        var metadata = await AnalyzeAsync(tests);
        var ofHelper = await AnalyzeAsync(helper);

        Assert.Equal(["xUnit"], metadata.TestFrameworks);
        Assert.True(metadata.IsTestProject);
        Assert.Equal((false, true), (ofHelper.IsTestProject, ofHelper.IsTestCode));
        Assert.Equal("It uses xUnit, but holds no test that can run.", ofHelper.TestProjectReason);
    }

    /// <summary>
    /// The frameworks are those of the finished project on Linux, whatever this machine is (#127). A project that has none
    /// there gets the ones for Windows.
    /// </summary>
    [Theory]
    [Trait("Category", "Integration")]
    [InlineData(
        """<TargetFrameworks>net10.0</TargetFrameworks><TargetFrameworks Condition=" '$(OS)' == 'Windows_NT' ">$(TargetFrameworks);net462;net472</TargetFrameworks>""",
        "net10.0", WindowsRequirementType.NotRequired)]
    [InlineData("<TargetFrameworks>$(Shared);net9.0</TargetFrameworks>", "net10.0;net9.0", WindowsRequirementType.NotRequired)]
    [InlineData("", "net8.0", WindowsRequirementType.NotRequired)]
    [InlineData(
        """<TargetFramework></TargetFramework><TargetFrameworks Condition=" '$(OS)' == 'Windows_NT' ">net48;net472</TargetFrameworks>""",
        "net48;net472", WindowsRequirementType.Required)]
    public async Task AnalyzeAsync_Frameworks_AreThoseOfTheFinishedProjectOnLinux(
        string properties, string expected, WindowsRequirementType windows)
    {
        Write("Directory.Build.props", """
            <Project><PropertyGroup><Shared>net10.0</Shared><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>
            """);
        var project = Write("Lib/Lib.csproj", $"""
            <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
            {(properties.Length > 0 && !properties.Contains("<TargetFramework>") ? "<TargetFramework></TargetFramework>" : "")}
            {properties}
            </PropertyGroup></Project>
            """);
        Write("Lib/Lib.cs", "public class Lib { }");

        var metadata = await AnalyzeAsync(project);

        Assert.Equal(("msbuild", ""), (metadata.ProjectSource, metadata.ProjectSourceReason));
        Assert.Equal(expected.Split(';'), metadata.BuildTargets);
        Assert.Equal(windows, metadata.WindowsRequirement);
    }

    public void Dispose()
    {
        Directory.Delete(_root, true);
    }

    private static async Task<ProjectBuildMetadataModel> AnalyzeAsync(string projectPath)
    {
        using var workspace = new StaticAnalysisWorkspace();
        var project = await workspace.OpenProjectAsync(projectPath);
        return await new ProjectBuildAnalysisService().AnalyzeAsync(project);
    }

    private string Write(string path, string content)
    {
        var file = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
        return file;
    }
}
