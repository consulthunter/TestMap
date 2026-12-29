using System.Text.Json;
using TestMap.Models.Code;
using TestMap.Models.Configuration.Runtime;
using TestMap.Rules;
using TestMap.Services.TestExecution.Plan;

namespace TestMap.UnitTests.TestExecution.Plan;

public sealed class TestsRunTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("testmap-tests-run-").FullName;
    private readonly List<string> _asked = [];

    public void Dispose()
    {
        Directory.Delete(_root, true);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Run_WhenEveryCommandLeftCoverage_NeedsNoSecondTool()
    {
        var run = await RunAsync(Command("tests-1", "coverage/a.trx", "coverage/x/a.cobertura.xml"), Command("tests-2", "coverage/b.trx", "coverage/y/b.cobertura.xml"));

        Assert.Equal(["tests: "], _asked);
        Assert.Null(run.Second);
        Assert.Empty(run.RepeatedResults());
        Assert.Equal(["coverage/x/a.cobertura.xml", "coverage/y/b.cobertura.xml"], run.CoverageFiles());
    }

    /// <summary>
    /// Only the command that left no coverage runs again, and then its first results don't count twice. One that took all
    /// its time would take it again.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Run_AsksTheOtherToolOnlyWhereTheFirstLeftNothing()
    {
        var run = await RunAsync(
            Command("tests-1", "coverage/a.trx"), Command("tests-2") with { TimedOut = true, ExitCode = 124 },
            Command("tests-other-1", "coverage/a2.trx", "coverage/x/a.cobertura.xml"));

        Assert.Equal(["tests: ", "tests-other: tests-other-1"], _asked);
        Assert.Equal(["coverage/a.trx"], run.RepeatedResults());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task RepeatedResults_WithoutASecondResult_AreNone()
    {
        var run = await RunAsync(Command("tests-1", "coverage/a.trx"), Command("tests-2", "coverage/b.trx"));

        Assert.NotNull(run.Second);
        Assert.Empty(run.RepeatedResults());
    }

    /// <summary><c>dotnet test</c> ends well for a framework that a project doesn't have, and runs nothing.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task WithoutResults_NamesWhatRanNothingInEveryTry()
    {
        var run = await RunAsync(Command("tests-2"), Command("tests-other-1", "coverage/a.trx"));

        Assert.Equal(["b.csproj"], run.WithoutResults());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Description_HasEveryTryAndWhatWasMerged()
    {
        Directory.CreateDirectory(Path.Combine(_root, "coverage", "x"));
        File.WriteAllText(Path.Combine(_root, "coverage", "x", "a.cobertura.xml"), "<coverage />");
        var run = await RunAsync(
            Command("tests-1", "coverage/a.trx") with { ExitCode = 1 }, Command("tests-2", "coverage/b.trx", "coverage/y/b.cobertura.xml"),
            Command("tests-other-1", "coverage/a2.trx", "coverage/x/a.cobertura.xml"));
        var merge = new StepRecord(PlanSteps.Merge, 0,
            [Command("merge-1", "coverage/merged_r_raw.cobertura.xml") with { Inputs = ["coverage/x/a.cobertura.xml"] }]);

        var text = JsonDocument.Parse(run.DescribeCoverage(merge, _root)).RootElement;

        Assert.Equal("coverage-collection-v1", text.GetProperty("schemaVersion").GetString());
        Assert.Equal("Merged", text.GetProperty("status").GetString());
        // The last try of the first project went well.
        Assert.Equal(0, text.GetProperty("testReturnCode").GetInt32());
        Assert.Equal("Code Coverage;Format=Cobertura + XPlat Code Coverage", text.GetProperty("successfulCollector").GetString());
        Assert.Equal(
            ["1 XPlat Code Coverage a.csproj 1", "2 Code Coverage;Format=Cobertura a.csproj 0", "3 XPlat Code Coverage b.csproj 0"],
            text.GetProperty("providerAttempts").EnumerateArray().Select(x =>
                $"{x.GetProperty("order")} {x.GetProperty("collector")} {x.GetProperty("target")} {x.GetProperty("returnCode")}"));
        Assert.Matches("^[0-9a-f]{64}$",
            text.GetProperty("providerAttempts")[1].GetProperty("coverageArtifacts")[0].GetProperty("sha256").GetString());
        Assert.Equal("The coverage file of a.csproj is empty.", text.GetProperty("reason").GetString());
        Assert.Equal("coverage/y/b.cobertura.xml", text.GetProperty("merge").GetProperty("duplicateArtifacts")[0].GetString());
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(0, true, "NoArtifact")]
    [InlineData(1, true, "CollectionFailed")]
    [InlineData(1, false, "ProviderUnavailable")]
    public async Task Description_WithoutCoverage_SaysWhy(int exitCode, bool hasResults, string status)
    {
        string[] results = hasResults ? ["coverage/a.trx"] : [];
        var run = await RunAsync(new[] { "tests-1", "tests-2", "tests-other-1", "tests-other-2" }
            .Select(x => Command(x, results) with { ExitCode = exitCode }).ToArray());

        var text = JsonDocument.Parse(run.DescribeCoverage(null, _root)).RootElement;

        Assert.Equal(status, text.GetProperty("status").GetString());
        Assert.NotEqual(string.Empty, text.GetProperty("reason").GetString());
        Assert.Equal("NotAttempted", text.GetProperty("merge").GetProperty("status").GetString());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Description_WhenTheMergeFails_SaysSo()
    {
        var run = await RunAsync(Command("tests-1", "coverage/x/a.cobertura.xml"), Command("tests-2", "coverage/y/b.cobertura.xml"));

        var text = JsonDocument.Parse(run.DescribeCoverage(
            new StepRecord(PlanSteps.Merge, 127, [Command("merge-1") with { ExitCode = 127 }]), _root)).RootElement;

        Assert.Equal("MergeFailed", text.GetProperty("status").GetString());
    }

    /// <summary>Other people's code ran in that container, so the record can say anything.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Record_KeepsOnlyPathsInsideTheRepository()
    {
        var record = StepRecord.Read(
            """
            { "step": "tests", "exit_code": 0, "commands": [ { "name": "tests-1", "command": ["x"], "started": "", "seconds": 1.5,
              "exit_code": 0, "timed_out": false, "log": "tests-1.log", "inputs": ["../x"],
              "results": ["coverage/a.trx", "../a.trx", "/etc/passwd", "a/./b", "C:\\x", "C:x", "a//b", "", "a/../../b"] } ] }
            """);

        Assert.Equal(["coverage/a.trx"], record.Commands[0].Results);
        Assert.Empty(record.Commands[0].Inputs);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{ \"step\": \"tests\" }")]
    [InlineData("{ \"step\": \"tests\", \"exit_code\": 0, \"commands\": null }")]
    public void Record_ThatIsNone_IsAnError(string json)
    {
        Assert.Throws<InvalidDataException>(() => StepRecord.Read(json));
    }

    /// <param name="commands">What each command of the plan gives back. One that isn't here leaves nothing.</param>
    private Task<TestsRun> RunAsync(params CommandRecord[] commands)
    {
        var prepared = PlanWriter.ForRepository(
            "r", "/app/project",
            new RepositoryEnvironment
            {
                Answers = [new EnvironmentAnswer(EnvironmentRules.TargetFrameworkId, "net8.0", "", "", null, "")],
                Choices = new PlanChoices(
                    [new TestTarget("a.csproj", ["a.csproj"]), new TestTarget("b.csproj", ["b.csproj"])],
                    new Dictionary<string, CoverageCollectorType>
                    {
                        ["a.csproj"] = CoverageCollectorType.Coverlet, ["b.csproj"] = CoverageCollectorType.Coverlet
                    }, [], [])
            },
            new StepLimitConfig(), 0);
        return TestsRun.RunAsync(prepared, (step, only) =>
        {
            _asked.Add($"{step}: {string.Join(' ', only)}");
            var records = prepared.Plan.Commands(step)
                .Where(x => only.Count == 0 || only.Contains(x.Name))
                .Select(x => commands.FirstOrDefault(y => y.Name == x.Name) ?? Command(x.Name)).ToList();
            return Task.FromResult(new StepRecord(step, records.FirstOrDefault(x => x.ExitCode != 0)?.ExitCode ?? 0, records));
        });
    }

    private static CommandRecord Command(string name, params string[] results)
    {
        return new CommandRecord(name, ["x"], [], "2031-02-03T04:05:06Z", 1, 0, false, name + ".log", results);
    }
}
