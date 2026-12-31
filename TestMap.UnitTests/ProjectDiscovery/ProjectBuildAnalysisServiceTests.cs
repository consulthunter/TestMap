using Microsoft.CodeAnalysis;
using TestMap.Models.Code;
using TestMap.Services.ProjectDiscovery;
using TestMap.UnitTests.StaticAnalysis.TestDetection;

namespace TestMap.UnitTests.ProjectDiscovery;

public sealed class ProjectBuildAnalysisServiceTests : IDisposable
{
    private readonly List<string> _directoriesToDelete = [];

    /// <summary>
    /// Verifies that project analysis captures target frameworks, SDK version, test-project status, coverage collector, and non-Windows execution.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task AnalyzeAsync_WithCrossPlatformXunitProject_ReturnsBuildAndExecutionMetadata()
    {
        // Arrange
        var rootPath = CreateTemporaryDirectory();
        await File.WriteAllTextAsync(
            Path.Combine(rootPath, "global.json"),
            """
            {
              "sdk": {
                "version": "10.0.100"
              }
            }
            """);
        var projectPath = await WriteProjectFileAsync(
            rootPath,
            "Sample.Tests",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFrameworks>net8.0;net10.0</TargetFrameworks>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
                <PackageReference Include="xunit" Version="2.9.3" />
                <PackageReference Include="coverlet.collector" Version="6.0.4" />
              </ItemGroup>
            </Project>
            """);
        var service = CreateService();

        // Act
        var metadata = await service.AnalyzeAsync(CreateProject("Sample.Tests", projectPath));

        // Assert
        Assert.Equal(["net8.0", "net10.0"], metadata.BuildTargets);
        Assert.Equal("net10.0", metadata.DefaultBuildTarget);
        Assert.Equal(Path.Combine(rootPath, "global.json"), metadata.GlobalJsonPath);
        Assert.Equal("10.0.100", metadata.SdkVersion);
        Assert.Equal(["xUnit"], metadata.TestFrameworks);
        Assert.True(metadata.IsTestCode);
        Assert.False(metadata.UsesWindowsDesktop);
        Assert.Equal(WindowsRequirementType.NotRequired, metadata.WindowsRequirement);
        Assert.Equal(ExecutionSupportType.Supported, metadata.ExecutionSupport);
        Assert.Equal(CoverageCollectorType.Coverlet, metadata.CoverageCollector);
        Assert.Equal(3, metadata.BuildTargetsLine);
        Assert.False(metadata.IsTestProject);
        Assert.Equal("It uses xUnit, but holds no test that can run.", metadata.TestProjectReason);
        Assert.Contains("targets: net8.0, net10.0", metadata.Notes);
        Assert.Contains("coverage: Coverlet", metadata.Notes);
        Assert.Contains("windows: NotRequired", metadata.Notes);
        Assert.Contains("support: Supported", metadata.Notes);
    }

    /// <summary>
    /// MSBuild isn't there in these tests, so the project file alone has to do: the list that holds everywhere counts, and
    /// not the one for Windows with a name in it that only MSBuild can fill in (#127).
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task AnalyzeAsync_WithASecondListForWindows_TakesTheFirst()
    {
        var projectPath = await WriteProjectFileAsync(
            CreateTemporaryDirectory(),
            "Dom.Tests",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFrameworks>net10.0</TargetFrameworks>
                <TargetFrameworks Condition=" '$(OS)' == 'Windows_NT' ">$(TargetFrameworks);net462;net472</TargetFrameworks>
              </PropertyGroup>
            </Project>
            """);

        var metadata = await CreateService().AnalyzeAsync(CreateProject("Dom.Tests", projectPath));

        Assert.Equal(FinishedProject.FromProjectFile, metadata.ProjectSource);
        Assert.Equal(["net10.0"], metadata.BuildTargets);
        Assert.Equal(3, metadata.BuildTargetsLine);
        Assert.Equal(WindowsRequirementType.NotRequired, metadata.WindowsRequirement);
    }

    /// <summary>
    /// Verifies that Windows-targeted desktop projects are marked as requiring a Windows execution environment.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task AnalyzeAsync_WithWindowsDesktopProject_ReturnsWindowsRequired()
    {
        // Arrange
        var rootPath = CreateTemporaryDirectory();
        var projectPath = await WriteProjectFileAsync(
            rootPath,
            "Desktop.Tests",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net8.0-windows10.0.19041</TargetFramework>
                <UseWPF>true</UseWPF>
              </PropertyGroup>
            </Project>
            """);
        var service = CreateService();

        // Act
        var metadata = await service.AnalyzeAsync(CreateProject("Desktop.Tests", projectPath));

        // Assert
        Assert.Equal(["net8.0-windows10.0.19041"], metadata.BuildTargets);
        Assert.Equal("net8.0-windows10.0.19041", metadata.DefaultBuildTarget);
        Assert.True(metadata.UsesWindowsDesktop);
        Assert.Equal(WindowsRequirementType.Required, metadata.WindowsRequirement);
        Assert.Equal(ExecutionSupportType.Supported, metadata.ExecutionSupport);
        Assert.Equal(CoverageCollectorType.Unknown, metadata.CoverageCollector);
        Assert.Equal("sets UseWPF", metadata.WindowsRequirementReason);
        Assert.Equal(4, metadata.WindowsRequirementLine);
    }

    /// <summary>
    /// Verifies that non-Windows platform target frameworks are marked unsupported by the generic runner.
    /// </summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("net8.0-android", ExecutionSupportType.UnsupportedWorkload)]
    [InlineData("net8.0-ios", ExecutionSupportType.UnsupportedWorkload)]
    [InlineData("net8.0-maccatalyst", ExecutionSupportType.UnsupportedWorkload)]
    [InlineData("net8.0-tvos", ExecutionSupportType.UnsupportedWorkload)]
    [InlineData("net8.0-browser", ExecutionSupportType.UnsupportedWorkload)]
    [InlineData("net8.0-customos", ExecutionSupportType.UnsupportedPlatform)]
    public async Task AnalyzeAsync_WithUnsupportedPlatformTargetFramework_ReturnsUnsupportedExecutionSupport(
        string targetFramework,
        ExecutionSupportType expected)
    {
        // Arrange
        var rootPath = CreateTemporaryDirectory();
        var projectPath = await WriteProjectFileAsync(
            rootPath,
            "MobileLibrary",
            $$"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>{{targetFramework}}</TargetFramework>
              </PropertyGroup>
            </Project>
            """);
        var service = CreateService();

        // Act
        var metadata = await service.AnalyzeAsync(CreateProject("MobileLibrary", projectPath));

        // Assert
        Assert.Equal([targetFramework], metadata.BuildTargets);
        Assert.Equal(WindowsRequirementType.NotRequired, metadata.WindowsRequirement);
        Assert.Equal(expected, metadata.ExecutionSupport);
        Assert.Contains($"support: {expected}", metadata.Notes);
    }

    /// <summary>
    /// Verifies that explicit non-Windows TargetPlatformIdentifier values are marked unsupported by the generic runner.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task AnalyzeAsync_WithUnsupportedTargetPlatformIdentifier_ReturnsUnsupportedExecutionSupport()
    {
        // Arrange
        var rootPath = CreateTemporaryDirectory();
        var projectPath = await WriteProjectFileAsync(
            rootPath,
            "AndroidLibrary",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
                <TargetPlatformIdentifier>Android</TargetPlatformIdentifier>
              </PropertyGroup>
            </Project>
            """);
        var service = CreateService();

        // Act
        var metadata = await service.AnalyzeAsync(CreateProject("AndroidLibrary", projectPath));

        // Assert
        Assert.Equal(WindowsRequirementType.NotRequired, metadata.WindowsRequirement);
        Assert.Equal(ExecutionSupportType.UnsupportedWorkload, metadata.ExecutionSupport);
    }

    /// <summary>
    /// Verifies that Windows runtime identifiers without desktop properties are marked as likely requiring Windows.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task AnalyzeAsync_WithWindowsRuntimeIdentifier_ReturnsWindowsLikelyRequired()
    {
        // Arrange
        var rootPath = CreateTemporaryDirectory();
        var projectPath = await WriteProjectFileAsync(
            rootPath,
            "RuntimeSpecific",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
                <RuntimeIdentifier>win-x64</RuntimeIdentifier>
              </PropertyGroup>
            </Project>
            """);
        var service = CreateService();

        // Act
        var metadata = await service.AnalyzeAsync(CreateProject("RuntimeSpecific", projectPath));

        // Assert
        Assert.Equal("win-x64", metadata.RuntimeIdentifier);
        Assert.Equal(WindowsRequirementType.LikelyRequired, metadata.WindowsRequirement);
        Assert.False(metadata.UsesWindowsDesktop);
        Assert.False(metadata.IsTestProject);
        Assert.Equal("has the runtime identifier win-x64", metadata.WindowsRequirementReason);
    }

    /// <summary>
    /// Verifies that SDK-style legacy .NET Framework targets require a Windows build environment.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task AnalyzeAsync_WithLegacyNetFrameworkTarget_ReturnsWindowsRequired()
    {
        // Arrange
        var rootPath = CreateTemporaryDirectory();
        var projectPath = await WriteProjectFileAsync(
            rootPath,
            "LegacyLibrary",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFrameworks>net472;netstandard2.0</TargetFrameworks>
              </PropertyGroup>
            </Project>
            """);
        var service = CreateService();

        // Act
        var metadata = await service.AnalyzeAsync(CreateProject("LegacyLibrary", projectPath));

        // Assert
        Assert.Equal(["net472", "netstandard2.0"], metadata.BuildTargets);
        Assert.Equal(WindowsRequirementType.Required, metadata.WindowsRequirement);
        Assert.Equal("targets net472, the old .NET Framework", metadata.WindowsRequirementReason);
    }

    /// <summary>
    /// Verifies that old non-SDK-style TargetFrameworkVersion values are normalized and require Windows.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task AnalyzeAsync_WithLegacyTargetFrameworkVersion_NormalizesTargetAndReturnsWindowsRequired()
    {
        // Arrange
        var rootPath = CreateTemporaryDirectory();
        var projectPath = await WriteProjectFileAsync(
            rootPath,
            "LegacyTests",
            """
            <?xml version="1.0" encoding="utf-8"?>
            <Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <PropertyGroup>
                <TargetFrameworkVersion>v4.8</TargetFrameworkVersion>
              </PropertyGroup>
            </Project>
            """);
        var service = CreateService();

        // Act
        var metadata = await service.AnalyzeAsync(CreateProject("LegacyTests", projectPath));

        // Assert
        Assert.Equal(["net48"], metadata.BuildTargets);
        Assert.Equal("net48", metadata.DefaultBuildTarget);
        Assert.Equal(WindowsRequirementType.Required, metadata.WindowsRequirement);
        Assert.Equal("targets net48, the old .NET Framework", metadata.WindowsRequirementReason);
    }

    /// <summary>
    /// Verifies that explicit IsTestProject and Microsoft code coverage packages are captured even without conventional test project names.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task AnalyzeAsync_WithExplicitTestProjectAndMicrosoftCoverage_ReturnsTestMetadata()
    {
        // Arrange
        var rootPath = CreateTemporaryDirectory();
        var projectPath = await WriteProjectFileAsync(
            rootPath,
            "QualityChecks",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <IsTestProject>true</IsTestProject>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.CodeCoverage" Version="17.14.1" />
              </ItemGroup>
            </Project>
            """);
        var service = CreateService();

        // Act
        var metadata = await service.AnalyzeAsync(CreateProject("QualityChecks", projectPath));

        // Assert
        Assert.False(metadata.IsTestProject);
        Assert.Equal(CoverageCollectorType.MicrosoftCodeCoverage, metadata.CoverageCollector);
        Assert.Equal(WindowsRequirementType.NotRequired, metadata.WindowsRequirement);
        Assert.Equal("It uses no test framework and holds no test.", metadata.TestProjectReason);
    }

    /// <summary>
    /// Verifies that missing project files produce a safe metadata result instead of throwing.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task AnalyzeAsync_WithMissingProjectFile_ReturnsMissingPathNote()
    {
        // Arrange
        var rootPath = CreateTemporaryDirectory();
        var missingProjectPath = Path.Combine(rootPath, "Missing.csproj");
        var service = CreateService();

        // Act
        var metadata = await service.AnalyzeAsync(CreateProject("Missing", missingProjectPath));

        // Assert
        Assert.Empty(metadata.BuildTargets);
        Assert.False(metadata.IsTestProject);
        Assert.Equal(WindowsRequirementType.Unknown, metadata.WindowsRequirement);
        Assert.Equal("Project file path is missing.", metadata.Notes);
    }

    /// <summary>
    /// Verifies that a singular TargetFramework takes precedence over TargetFrameworks when both are present.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task AnalyzeAsync_WithTargetFrameworkAndTargetFrameworks_UsesSingularTargetFramework()
    {
        // Arrange
        var rootPath = CreateTemporaryDirectory();
        var projectPath = await WriteProjectFileAsync(
            rootPath,
            "ConflictingTargets",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <TargetFrameworks>net8.0;net9.0</TargetFrameworks>
              </PropertyGroup>
            </Project>
            """);

        // Act
        var metadata = await CreateService().AnalyzeAsync(CreateProject("ConflictingTargets", projectPath));

        // Assert
        Assert.Equal(["net10.0"], metadata.BuildTargets);
        Assert.Equal("net10.0", metadata.DefaultBuildTarget);
    }

    /// <summary>
    /// Verifies that multi-value target and runtime properties are trimmed and de-duplicated case-insensitively.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task AnalyzeAsync_WithDuplicateMultiValueProperties_ReturnsDistinctTrimmedValues()
    {
        // Arrange
        var rootPath = CreateTemporaryDirectory();
        var projectPath = await WriteProjectFileAsync(
            rootPath,
            "MultiTarget",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFrameworks> net8.0 ; NET8.0 ; net10.0 </TargetFrameworks>
                <RuntimeIdentifiers> linux-x64 ; win-x64 ; WIN-X64 </RuntimeIdentifiers>
              </PropertyGroup>
            </Project>
            """);

        // Act
        var metadata = await CreateService().AnalyzeAsync(CreateProject("MultiTarget", projectPath));

        // Assert
        Assert.Equal(["net8.0", "net10.0"], metadata.BuildTargets);
        Assert.Equal(["linux-x64", "win-x64"], metadata.RuntimeIdentifiers);
        Assert.Equal(WindowsRequirementType.LikelyRequired, metadata.WindowsRequirement);
        Assert.Equal("lists the runtime identifier win-x64", metadata.WindowsRequirementReason);
    }

    /// <summary>
    /// Verifies that PackageReference Update attributes are included when detecting test and coverage packages.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task AnalyzeAsync_WithPackageReferenceUpdateAttributes_DetectsPackages()
    {
        // Arrange
        var rootPath = CreateTemporaryDirectory();
        var projectPath = await WriteProjectFileAsync(
            rootPath,
            "PackageUpdateProject",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Update="NUnit" Version="4.0.0" />
                <PackageReference Update="Microsoft.Testing.Extensions.CodeCoverage" Version="17.14.1" />
              </ItemGroup>
            </Project>
            """);

        // Act
        var metadata = await CreateService().AnalyzeAsync(CreateProject("PackageUpdateProject", projectPath));

        // Assert
        Assert.Equal(["NUnit"], metadata.TestFrameworks);
        Assert.Equal(CoverageCollectorType.MicrosoftCodeCoverage, metadata.CoverageCollector);
    }

    /// <summary>
    /// The code decides: xUnit's own packages call every library that uses them a test project.
    /// </summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("public class ParserTests { [Fact] public void Reads() { } }", true, "It holds tests, such as ParserTests.Reads.")]
    [InlineData("public abstract class Spec { [Fact] public void Holds() { } } public class JsonSpec : Spec { }", true, "It holds tests, such as JsonSpec.Holds.")]
    [InlineData("public abstract class Spec { [Fact] public void Holds() { } }", false, "It uses xUnit, but holds no test that can run.")]
    [InlineData("public class SlowFactAttribute : FactAttribute { } public static class Helper { public static void Wait() { } }", false, "It uses xUnit, but holds no test that can run.")]
    public async Task AnalyzeAsync_ProjectThatUsesAFramework_IsATestProjectOnlyWithATest(
        string code, bool expected, string reason)
    {
        var projectPath = await WriteProjectFileAsync(
            CreateTemporaryDirectory(),
            "Sample",
            "<Project><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup></Project>");

        var metadata = await CreateService().AnalyzeAsync(FrameworkAssemblies.CreateProject(
            projectPath, "using Xunit; " + code, FrameworkAssemblies.XUnit));

        Assert.Equal(expected, metadata.IsTestProject);
        Assert.Equal(reason, metadata.TestProjectReason);
        Assert.Equal(["xUnit"], metadata.TestFrameworks);
        Assert.True(metadata.IsTestCode);
    }

    /// <summary>Without its packages the compiler finds no framework, so the names in the project and the code count.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task AnalyzeAsync_WhenThePackagesDidNotLoad_FindsTheTestsByName()
    {
        var projectPath = await WriteProjectFileAsync(
            CreateTemporaryDirectory(),
            "Sample",
            "<Project><ItemGroup><PackageReference Include=\"TUnit\" Version=\"1.0.0\" /></ItemGroup></Project>");

        var metadata = await CreateService().AnalyzeAsync(FrameworkAssemblies.CreateProject(
            projectPath, "public class ParserTests { [Test] public void Reads() { } }"));

        Assert.Equal(["TUnit"], metadata.TestFrameworks);
        Assert.True(metadata.IsTestProject);
        Assert.Equal(
            "It holds tests, such as ParserTests.Reads. Nothing sets IsTestProject, so dotnet test may leave it out.",
            metadata.TestProjectReason);
    }

    /// <summary>
    /// Verifies that invalid global.json files are tolerated while still reporting the file path.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task AnalyzeAsync_WithInvalidGlobalJson_ReturnsEmptySdkVersionAndGlobalJsonPath()
    {
        // Arrange
        var rootPath = CreateTemporaryDirectory();
        var globalJsonPath = Path.Combine(rootPath, "global.json");
        await File.WriteAllTextAsync(globalJsonPath, "{ invalid json");
        var projectPath = await WriteProjectFileAsync(
            rootPath,
            "InvalidGlobalJson",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """);

        // Act
        var metadata = await CreateService().AnalyzeAsync(CreateProject("InvalidGlobalJson", projectPath));

        // Assert
        Assert.Equal(globalJsonPath, metadata.GlobalJsonPath);
        Assert.Equal(string.Empty, metadata.SdkVersion);
    }

    /// <summary>
    /// Verifies that Windows target platform and Windows package references influence execution environment detection.
    /// </summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("<TargetPlatformIdentifier>Windows</TargetPlatformIdentifier>", WindowsRequirementType.Required)]
    [InlineData("<UseWindowsForms>true</UseWindowsForms>", WindowsRequirementType.Required)]
    [InlineData("<PackageReference Include=\"Microsoft.Windows.Compatibility\" Version=\"8.0.0\" />", WindowsRequirementType.LikelyRequired)]
    public async Task AnalyzeAsync_WithWindowsSignals_ReturnsExpectedWindowsRequirement(
        string projectSignal,
        WindowsRequirementType expected)
    {
        // Arrange
        var rootPath = CreateTemporaryDirectory();
        var isPackageReference = projectSignal.Contains("PackageReference", StringComparison.Ordinal);
        var projectPath = await WriteProjectFileAsync(
            rootPath,
            "WindowsSignal",
            $$"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                {{(isPackageReference ? string.Empty : projectSignal)}}
              </PropertyGroup>
              <ItemGroup>
                {{(isPackageReference ? projectSignal : string.Empty)}}
              </ItemGroup>
            </Project>
            """);

        // Act
        var metadata = await CreateService().AnalyzeAsync(CreateProject("WindowsSignal", projectPath));

        // Assert
        Assert.Equal(expected, metadata.WindowsRequirement);
        Assert.NotEmpty(metadata.WindowsRequirementReason);
        Assert.NotNull(metadata.WindowsRequirementLine);
    }

    /// <summary>
    /// Verifies that malformed project XML produces safe default metadata instead of throwing.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task AnalyzeAsync_WithMalformedProjectXml_ReturnsSafeDefaults()
    {
        // Arrange
        var rootPath = CreateTemporaryDirectory();
        var projectPath = await WriteProjectFileAsync(
            rootPath,
            "Malformed",
            "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework>");

        // Act
        var metadata = await CreateService().AnalyzeAsync(CreateProject("Malformed", projectPath));

        // Assert
        Assert.Empty(metadata.BuildTargets);
        Assert.False(metadata.IsTestProject);
        Assert.Equal(WindowsRequirementType.Unknown, metadata.WindowsRequirement);
        Assert.Equal(CoverageCollectorType.Unknown, metadata.CoverageCollector);
        Assert.Empty(metadata.WindowsRequirementReason);
    }

    public void Dispose()
    {
        foreach (var directory in Enumerable.Reverse(_directoriesToDelete))
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }

    private static ProjectBuildAnalysisService CreateService()
    {
        return new ProjectBuildAnalysisService();
    }

    private string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "TestMap.UnitTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        _directoriesToDelete.Add(path);
        return path;
    }

    private static async Task<string> WriteProjectFileAsync(string directory, string projectName, string contents)
    {
        var projectPath = Path.Combine(directory, $"{projectName}.csproj");
        await File.WriteAllTextAsync(projectPath, contents);
        return projectPath;
    }

    private static Project CreateProject(string name, string projectPath)
    {
        var workspace = new AdhocWorkspace();
        var projectInfo = ProjectInfo.Create(
            ProjectId.CreateNewId(),
            VersionStamp.Create(),
            name,
            name,
            LanguageNames.CSharp,
            filePath: projectPath);

        return workspace.AddProject(projectInfo);
    }
}
