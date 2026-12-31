using System.Diagnostics;
using System.Text;
using TestMap.Models.Code;
using TestMap.Rules;

namespace TestMap.IntegrationTests.ProjectDiscovery;

public sealed class TargetFrameworkIntegrationTests
{
    /// <summary>What the tests run as, what a library lists, and which of those is read. Null when the build takes none.</summary>
    private static readonly (string OfTests, string Listed, string? Expected)[] Cases =
    [
        ("net9.0", "net472;netstandard2.0;net8.0;net10.0", "net8.0"),
        ("net8.0", "netstandard2.0;netstandard2.1;net10.0", "netstandard2.1"),
        ("net8.0", "netcoreapp3.1;netstandard2.1;net6.0", "net6.0"),
        ("net8.0", "net8.0-windows;net6.0", "net6.0"),
        ("net8.0", "net472;net48", null),
        ("net8.0-windows", "net8.0;net8.0-windows;net6.0-windows", "net8.0-windows"),
        ("net8.0-windows", "net6.0-windows;net7.0", "net7.0"),
        ("net8.0-windows", "net8.0-windows10.0.19041;net6.0", "net6.0"),
        ("net8.0-windows10.0.19041", "net8.0-windows;net8.0-windows10.0.17763;net8.0", "net8.0-windows10.0.17763"),
        ("netcoreapp3.1", "net6.0;netstandard2.1;netcoreapp2.1", "netcoreapp2.1"),
        ("netcoreapp2.1", "netstandard2.1;netstandard2.0;net472", "netstandard2.0"),
        ("net472", "net8.0;netstandard2.0;net461", "net461"),
        ("net472", "net48;netstandard1.3;netstandard2.0;netstandard2.1", "netstandard2.0"),
        ("net462", "net46;net462;net461", "net462")
    ];

    /// <summary>
    /// TestMap decides which framework of a library to read, and NuGet decides which one the tests get. The two have to agree,
    /// or the code that is read isn't the code that ran (#126). So the build's own task is asked the same.
    /// </summary>
    [Fact]
    [Trait("Category", "Integration")]
    public void ProjectFramework_IsTheOneThatTheBuildTakes()
    {
        Assert.Equal(
            Cases.Select(x => $"{x.OfTests} of {x.Listed}:{(x.Expected == null ? "" : $" {x.Expected}")}"),
            AskTheBuild());
        Assert.All(Cases, x => Assert.Equal(
            x.Expected ?? "net48",
            EnvironmentRules.ProjectFramework(new CSharpProjectModel([], [], x.Listed.Split(';').ToList()), x.OfTests)));
    }

    private static List<string> AskTheBuild()
    {
        var questions = new StringBuilder();
        for (var i = 0; i < Cases.Length; i++)
        {
            var listed = Cases[i].Listed.Replace(";", "%3B");
            questions.Append($"""
                <ItemGroup><Asked{i} Include="Library.csproj" TargetFrameworks="{listed}" HasSingleTargetFramework="false" /></ItemGroup>
                <GetReferenceNearestTargetFrameworkTask AnnotatedProjectReferences="@(Asked{i})" CurrentProjectName="Tests"
                                                        CurrentProjectTargetFramework="{Cases[i].OfTests}" ContinueOnError="true">
                  <Output ItemName="Answer{i}" TaskParameter="AssignedProjects" />
                </GetReferenceNearestTargetFrameworkTask>
                <Message Importance="high" Text="ANSWER {Cases[i].OfTests} of {listed}: %(Answer{i}.NearestTargetFramework)" />
                """);
        }

        var folder = Directory.CreateTempSubdirectory("testmap-frameworks-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "ask.proj"), $"""
                <Project>
                  <UsingTask TaskName="NuGet.Build.Tasks.GetReferenceNearestTargetFrameworkTask"
                             AssemblyFile="$(MSBuildToolsPath)/NuGet.Build.Tasks.dll" />
                  <Target Name="Ask">{questions}</Target>
                </Project>
                """);
            var start = new ProcessStartInfo("dotnet", "msbuild ask.proj -t:Ask -nologo -v:m")
            {
                WorkingDirectory = folder, RedirectStandardOutput = true
            };
            // The test host points these at the MSBuild that it loaded itself.
            foreach (var name in new[] { "MSBUILD_EXE_PATH", "MSBuildExtensionsPath", "MSBuildSDKsPath" })
                start.Environment.Remove(name);
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return output.Split('\n')
                .Select(x => x.Trim())
                .Where(x => x.StartsWith("ANSWER "))
                .Select(x => x["ANSWER ".Length..])
                .ToList();
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
