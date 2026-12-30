using Microsoft.Build.Locator;
using Microsoft.CodeAnalysis;
using TestMap.Services.StaticAnalysis;

namespace TestMap.IntegrationTests.StaticAnalysis;

public sealed class StaticAnalysisWorkspaceIntegrationTests
{
    /// <summary>
    /// Refreshing a project also loads the projects it references. Opening one of those afterwards
    /// must return the loaded project: asking MSBuildWorkspace to load it again throws "is already
    /// part of the workspace" (pilot V6, gridify: code metrics after a tool attempt that added no tests).
    /// </summary>
    [Fact]
    [Trait("Category", "Integration")]
    public async Task OpenProjectAsync_ProjectLoadedAsReferenceOfRefreshedProject_ReturnsLoadedProject()
    {
        RegisterMSBuild();
        var root = Path.Combine(Path.GetTempPath(), "testmap-workspace-" + Guid.NewGuid().ToString("N"));
        try
        {
            var referenced = WriteProject(root, "Shared.Tests", references: []);
            var referencing = WriteProject(root, "Integration.Tests", references: [referenced]);
            using var workspace = new StaticAnalysisWorkspace();

            var refreshed = await workspace.RefreshProjectAsync(referencing);
            var opened = await workspace.OpenProjectAsync(referenced);

            Assert.Equal("Integration.Tests", refreshed.Name);
            Assert.Equal(Path.GetFullPath(referenced), opened.FilePath, ignoreCase: true);
            Assert.Contains(opened.Documents, document => document.Name == "Shared.TestsType.cs");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// SDK 1.0.0 is on no machine, so .NET refuses to work in this repository. Analysis loads it with
    /// the SDK that is there and leaves global.json as it was.
    /// </summary>
    [Fact]
    [Trait("Category", "Integration")]
    public async Task OpenSolutionAsync_WhenGlobalJsonAsksForAMissingSdk_LoadsWithTheInstalledOne()
    {
        RegisterMSBuild();
        var root = Path.Combine(Path.GetTempPath(), "testmap-workspace-" + Guid.NewGuid().ToString("N"));
        try
        {
            var project = WriteProject(root, "Pinned", references: []);
            var solution = Path.Combine(root, "All.slnx");
            File.WriteAllText(solution, "<Solution><Project Path=\"Pinned/Pinned.csproj\" /></Solution>");
            var globalJson = Path.Combine(root, "global.json");
            const string content = """{ "sdk": { "version": "1.0.0", "rollForward": "disable" } }""";
            File.WriteAllText(globalJson, content);
            using var workspace = new StaticAnalysisWorkspace();

            var opened = Assert.Single((await workspace.OpenSolutionAsync(solution)).Projects);
            var compilation = await opened.GetCompilationAsync();
            var refreshed = await workspace.RefreshProjectAsync(project);

            Assert.Equal("Pinned", opened.Name);
            Assert.DoesNotContain(compilation!.GetDiagnostics(), x => x.Severity == DiagnosticSeverity.Error);
            Assert.Equal("Pinned", refreshed.Name);
            Assert.Equal(content, File.ReadAllText(globalJson));
            var pin = Assert.Single(workspace.IgnoredSdkPins);
            Assert.Equal(globalJson, pin.GlobalJsonPath);
            Assert.Equal("1.0.0 (rollForward: disable)", pin.RequestedSdk);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// The rollback after an attempt deletes every obj folder. Without a new restore the next attempt's code was read
    /// without its packages and implicit usings, so each method with such a type looked like another one.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Category", "Integration")]
    public async Task RefreshProjectAsync_WhenTheObjFoldersAreGone_RestoresAgain(bool withSolution)
    {
        RegisterMSBuild();
        var root = Path.Combine(Path.GetTempPath(), "testmap-workspace-" + Guid.NewGuid().ToString("N"));
        try
        {
            var shared = WriteProject(root, "Shared", references: []);
            var project = WriteProject(root, "App", references: [shared]);
            var solution = Path.Combine(root, "All.slnx");
            File.WriteAllText(
                solution, "<Solution><Project Path=\"Shared/Shared.csproj\" /><Project Path=\"App/App.csproj\" /></Solution>");
            using var workspace = new StaticAnalysisWorkspace();
            if (withSolution) await workspace.OpenSolutionAsync(solution);
            await workspace.RefreshProjectAsync(project);
            var assets = Path.Combine(root, "App", "obj", "project.assets.json");
            Assert.True(File.Exists(assets));

            Directory.Delete(Path.Combine(root, "App", "obj"), recursive: true);
            Directory.Delete(Path.Combine(root, "Shared", "obj"), recursive: true);
            await workspace.RefreshProjectAsync(project);

            Assert.True(File.Exists(assets));
            Assert.True(File.Exists(Path.Combine(root, "Shared", "obj", "project.assets.json")));
            var written = File.GetLastWriteTimeUtc(assets);
            await workspace.RefreshProjectAsync(project);
            Assert.Equal(written, File.GetLastWriteTimeUtc(assets));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Each project is there once, in the framework that it is read for, with what it uses there (#126).</summary>
    [Theory]
    [Trait("Category", "Integration")]
    [InlineData("net9.0", "net472;netstandard2.0;net8.0;net10.0", "net8.0")]
    [InlineData("net8.0", "netcoreapp3.1;netstandard2.1;net6.0", "net6.0")]
    public async Task ReadFor_LeavesOneVersionOfAProject(string ofTests, string ofLibrary, string expected)
    {
        RegisterMSBuild();
        var root = Directory.CreateTempSubdirectory("testmap-workspace-").FullName;
        try
        {
            File.WriteAllText(
                Path.Combine(root, "nuget.config"), "<configuration><packageSources><clear /></packageSources></configuration>");
            var library = WriteProject(root, "Library", references: [], frameworks: ofLibrary);
            var tests = WriteProject(root, "Checks", references: [library], frameworks: $"net10.0;{ofTests}");
            using var workspace = new StaticAnalysisWorkspace();
            Assert.True((await workspace.OpenProjectAsync(tests)).Solution.ProjectIds.Count > 2);

            workspace.ReadFor(new Dictionary<string, string> { [tests] = ofTests, [library] = expected });

            string[] names = [$"Checks({ofTests})", $"Library({expected})"];
            var opened = await workspace.OpenProjectAsync(tests);
            Assert.Equal(names, opened.Solution.Projects.Select(x => x.Name).Order());
            Assert.Equal(names[0], opened.Name);
            Assert.Equal(names[1], (await workspace.OpenProjectAsync(library)).Name);
            var refreshed = await workspace.RefreshProjectAsync(tests);
            Assert.Equal(names, refreshed.Solution.Projects.Select(x => x.Name).Order());
            var used = Assert.Single(refreshed.ProjectReferences);
            Assert.Equal(names[1], refreshed.Solution.GetProject(used.ProjectId)!.Name);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void RegisterMSBuild()
    {
        if (!MSBuildLocator.IsRegistered) MSBuildLocator.RegisterDefaults();
    }

    private static string WriteProject(string root, string name, IReadOnlyList<string> references, string frameworks = "net10.0")
    {
        var directory = Path.Combine(root, name);
        Directory.CreateDirectory(directory);
        var projectReferences = string.Join(
            Environment.NewLine,
            references.Select(path => $"    <ProjectReference Include=\"{path}\" />"));
        var projectPath = Path.Combine(directory, name + ".csproj");
        File.WriteAllText(projectPath, $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                {(frameworks.Contains(';') ? $"<TargetFrameworks>{frameworks}</TargetFrameworks>" : $"<TargetFramework>{frameworks}</TargetFramework>")}
              </PropertyGroup>
              <ItemGroup>
            {projectReferences}
              </ItemGroup>
            </Project>
            """);
        File.WriteAllText(
            Path.Combine(directory, name + "Type.cs"),
            $"namespace {name.Replace('.', '_')}; public class {name.Replace(".", "")}Type {{ }}");
        return projectPath;
    }
}
