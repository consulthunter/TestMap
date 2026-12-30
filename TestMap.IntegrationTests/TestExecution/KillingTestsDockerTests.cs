using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Models.Code;
using TestMap.Models.Configuration.Runtime;
using TestMap.Models.Coverage;
using TestMap.Models.MutationTesting;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Repositories.MutationTesting;
using TestMap.Rules;
using TestMap.Services.TestExecution.Plan;

namespace TestMap.IntegrationTests.TestExecution;

/// <summary>
/// What Stryker itself does with TestMap's command. It needs Docker, the shared image that <c>setup</c> makes, and a
/// network for the packages, so it runs only when <c>TESTMAP_DOCKER_TESTS</c> is 1.
/// </summary>
public sealed class KillingTestsDockerTests : IDisposable
{
    private const string Image = "testmap4/validation-sdk-all:latest";
    private const string Root = "/app/project";

    // Six that notice, each slow and one after the other: a test that has started ends even when Stryker stops the run,
    // so with fewer or faster ones all would be named without --disable-bail too.
    private const string Tests = """
        using System.Threading;
        using Xunit;

        namespace Shop.Tests;

        public class PriceTests
        {
            [Fact] public void Adds1() { Thread.Sleep(1500); Assert.Equal(3, Price.Add(2, 1)); }
            [Fact] public void Adds2() { Thread.Sleep(1500); Assert.Equal(4, Price.Add(2, 2)); }
            [Fact] public void Adds3() { Thread.Sleep(1500); Assert.Equal(5, Price.Add(2, 3)); }
            [Fact] public void Adds4() { Thread.Sleep(1500); Assert.Equal(6, Price.Add(2, 4)); }
            [Fact] public void Adds5() { Thread.Sleep(1500); Assert.Equal(7, Price.Add(2, 5)); }
            [Fact] public void Adds6() { Thread.Sleep(1500); Assert.Equal(8, Price.Add(2, 6)); }
            [Fact] public void AddsNothing() { Assert.Equal(2, Price.Add(2, 0)); }
        }
        """;

    private readonly string _repository = Directory.CreateTempSubdirectory("testmap4-killers-").FullName;

    [DockerFact]
    [Trait("Category", "Docker")]
    public async Task AMutantThatSeveralTestsKill_HasThemAllInTheDatabase()
    {
        Write("src/Shop/Shop.csproj", Project(string.Empty));
        Write("src/Shop/Price.cs", "namespace Shop;\n\npublic static class Price\n{\n    public static int Add(int a, int b) { return a + b; }\n}\n");
        Write("tests/Shop.Tests/Shop.Tests.csproj", Project("""
              <ItemGroup>
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
                <PackageReference Include="xunit" Version="2.9.3" />
                <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
                <ProjectReference Include="../../src/Shop/Shop.csproj" />
              </ItemGroup>
            """));
        Write("tests/Shop.Tests/PriceTests.cs", Tests);
        const string testProject = "tests/Shop.Tests/Shop.Tests.csproj";
        var plan = PlanWriter.ForMethod(
            "run", Root, testProject, "net10.0", CoverageCollectorType.Coverlet,
            PlanRules.MutationSource("src/Shop/Shop.csproj", true, testProject), new StepLimitConfig(), 1);

        await RunAsync(Assert.Single(plan.Plan.Commands(PlanSteps.Mutation)));

        var json = await File.ReadAllTextAsync(Path.Combine(_repository, "mutation/Shop_run/reports/mutation-report.json"));
        var report = JsonSerializer.Deserialize<StrykerMutationResults>(json)!;
        Assert.Equal(["Adds1", "Adds2", "Adds3", "Adds4", "Adds5", "Adds6"], await SaveAndReadKillersAsync(report));
    }

    /// <summary>Of the mutant that subtracts. The last test adds nothing, so it can't notice.</summary>
    private static async Task<List<string>> SaveAndReadKillersAsync(StrykerMutationResults report)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new TestMapDbContext(
            new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        // Only the test class matters here, and its file, project and solution don't.
        await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF");
        db.Files.Add(new FileEntity { Id = 1, FilePath = $"{Root}/tests/Shop.Tests/PriceTests.cs" });
        db.Objects.Add(new ObjectEntity { Id = 1, FileId = 1, Name = "PriceTests" });
        db.Members.AddRange(Tests.Split('\n').Where(x => x.Contains("[Fact]")).Select(line => new MemberEntity
        {
            ObjectEntityId = 1, Name = line.Split("void ")[1].Split('(')[0], Signature = line, ContentHash = line,
            FullString = line.Trim(), IsTestMember = true, OriginKind = MemberOrigin.Baseline
        }));
        await db.SaveChangesAsync();

        await new MutationTestingReportRepository(db).InsertOrUpdateAsync(report, null, 100);

        return await (
                from test in db.MutantTests
                join result in db.MutantResults on test.MutantResultId equals result.Id
                join mutant in db.Mutants on result.MutantId equals mutant.Id
                join member in db.Members on test.TestMemberId equals member.Id
                where test.Killed && mutant.Replacement == "a - b"
                orderby member.Name
                select member.Name)
            .ToListAsync();
    }

    private async Task RunAsync(PlanCommand command)
    {
        List<string> arguments =
        [
            "run", "--rm", "--volume", $"{_repository}:{Root}", "--workdir", $"{Root}/{command.Folder}", "--entrypoint",
            command.Command[0].Word!, Image, .. command.Command.Skip(1).Select(x => x.Word!)
        ];
        using var process = Process.Start(new ProcessStartInfo("docker", arguments)
        {
            RedirectStandardOutput = true, RedirectStandardError = true
        })!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, await output + await errors);
    }

    private static string Project(string items)
    {
        return $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
            {items}
            </Project>
            """;
    }

    private void Write(string path, string content)
    {
        var file = Path.Combine(_repository, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content.Replace("\r\n", "\n"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_repository, true);
        }
        catch (UnauthorizedAccessException)
        {
            // On Linux the files that the container wrote can belong to another user.
        }
    }
}

/// <summary>A test that needs Docker. Without <c>TESTMAP_DOCKER_TESTS=1</c> it is skipped, and says so.</summary>
public sealed class DockerFactAttribute : FactAttribute
{
    public DockerFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("TESTMAP_DOCKER_TESTS") != "1")
            Skip = "Needs Docker and the shared image. Set TESTMAP_DOCKER_TESTS=1 to run it.";
    }
}
