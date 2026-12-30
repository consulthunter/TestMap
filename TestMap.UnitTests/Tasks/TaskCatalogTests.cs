using System.Text.Json;
using TestMap.Models.Configuration;
using TestMap.Services.Configuration;
using TestMap.Services.Tasks;

namespace TestMap.UnitTests.Tasks;

[Trait("Category", "Unit")]
public sealed class TaskCatalogTests
{
    private readonly TaskCatalog _tasks = new(new AddTestsTask(), new StrengthenTestTask());

    [Theory]
    [InlineData("""{ }""", "add-tests")]
    [InlineData("""{ "ExperimentConfig": { "Task": "Strengthen-Test" } }""", "strengthen-test")]
    [InlineData("""{ "ExperimentConfig": { "Task": "add-tests", "MaxCoverageThreshold": 0.5, "CandidateSelectionStrategy": "Existing" } }""",
        "add-tests")]
    public void ForExperiment_FindsTheTaskByItsName(string json, string expected)
    {
        var config = Read(json);

        _tasks.Validate(config, RunMode.Experiment);

        Assert.Equal(expected, _tasks.ForExperiment(config.ExperimentConfig).Name);
    }

    [Theory]
    [InlineData(RunMode.Experiment, """{ "ExperimentConfig": { "Task": "fix-everything" } }""",
        "no task 'fix-everything'. Known are: 'add-tests', 'strengthen-test'")]
    [InlineData(RunMode.CollectTests, """{ "ExperimentConfig": { "Task": "" } }""", "no task ''")]
    [InlineData(RunMode.GenerateTests, """{ "TestingConfig": { "GenerationConfig": { "Task": "fix-everything" } } }""",
        "no task 'fix-everything'")]
    [InlineData(RunMode.GenerateTests, """{ "TestingConfig": { "GenerationConfig": { "Task": "strengthen-test" } } }""",
        "only for experiments")]
    [InlineData(RunMode.Experiment, """{ "ExperimentConfig": { "Task": "strengthen-test", "MaxCoverageThreshold": 0.99 } }""",
        "can't use ExperimentConfig.MaxCoverageThreshold")]
    [InlineData(RunMode.Experiment,
        """{ "ExperimentConfig": { "Task": "strengthen-test", "CandidateSelectionStrategy": "Existing", "MinCoverageThreshold": 0 } }""",
        "ExperimentConfig.CandidateSelectionStrategy and ExperimentConfig.MinCoverageThreshold")]
    public void Validate_NamesWhatTheTaskCannotDo(RunMode mode, string json, string expected)
    {
        var error = Assert.Throws<InvalidOperationException>(() => _tasks.Validate(Read(json), mode));

        Assert.Contains(expected, error.Message);
    }

    /// <summary>What an experiment is about doesn't matter for the other runs.</summary>
    [Fact]
    public void Validate_LooksOnlyAtTheTaskOfTheRun()
    {
        var config = Read("""{ "ExperimentConfig": { "Task": "fix-everything" } }""");

        _tasks.Validate(config, RunMode.GenerateTests);
        _tasks.Validate(config, RunMode.StaticAnalysis);
    }

    [Fact]
    public void BuiltIn_EachTaskHasItsOwnNameAndItsTexts()
    {
        var tasks = TaskCatalog.BuiltIn.All;

        Assert.Equal(tasks.Count, tasks.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(tasks, task =>
        {
            Assert.Matches("^[a-z]+(-[a-z]+)*$", task.Name);
            Assert.True(task.Version > 0);
            Assert.All(
                new[]
                {
                    task.Description.Summary, task.Description.Candidates, task.Description.Changes,
                    task.Description.Success, task.MayChange.Instruction, task.MayChange.Limits, task.NotFoundReason
                }, x => Assert.False(string.IsNullOrWhiteSpace(x)));
        });
    }

    private static TestMapConfig Read(string json)
    {
        return JsonSerializer.Deserialize<TestMapConfig>(json, ConfigJsonSerializer.CreateOptions())!;
    }
}
