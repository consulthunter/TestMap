using System.Text.Json;
using TestMap.Experiments.Tasks;
using TestMap.Models.Configuration;
using TestMap.Services.Configuration;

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
    [InlineData("""{ "ExperimentConfig": { "CandidateGaps": { "Kinds": "mutation", "MutationMethods": 5 } } }""", "add-tests")]
    [InlineData("""{ "ExperimentConfig": { "CandidateGaps": { "Kinds": "both", "CoverageMethods": 5, "MutationMethods": 5 } } }""",
        "add-tests")]
    [InlineData("""{ "ExperimentConfig": { "CandidateGaps": { "UntestedMethods": 5 } } }""", "add-tests")]
    [InlineData("""{ "ExperimentConfig": { "CandidateGaps": { "Kinds": "mutation", "MutationMethods": 5, "UntestedMethods": 5 } } }""",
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
    [InlineData(RunMode.Experiment,
        """{ "ExperimentConfig": { "Task": "strengthen-test", "CandidateGaps": { "Kinds": "mutation" } } }""",
        "can't use ExperimentConfig.CandidateGaps")]
    [InlineData(RunMode.Experiment, """{ "ExperimentConfig": { "CandidateGaps": { "CoverageMethods": 5 } } }""",
        "ExperimentConfig.CandidateGaps.MutationMethods isn't. Set both, or neither")]
    [InlineData(RunMode.Experiment, """{ "ExperimentConfig": { "CandidateGaps": { "MutationMethods": 5 } } }""",
        "ExperimentConfig.CandidateGaps.CoverageMethods isn't. Set both, or neither")]
    [InlineData(RunMode.Experiment,
        """{ "ExperimentConfig": { "CandidateGaps": { "Kinds": "coverage", "MutationMethods": 5 } } }""", "there is only one group")]
    [InlineData(RunMode.Experiment,
        """{ "ExperimentConfig": { "CandidateGaps": { "Kinds": "mutation", "CoverageMethods": 5, "MutationMethods": 5 } } }""",
        "there is only one group")]
    [InlineData(RunMode.GenerateTests,
        """{ "TestingConfig": { "GenerationConfig": { "TargetSelection": { "CandidateGaps": { "CoverageMethods": 0, "MutationMethods": 5 } } } } }""",
        "TargetSelection.CandidateGaps.CoverageMethods and")]
    [InlineData(RunMode.Experiment, """{ "ExperimentConfig": { "CandidateGaps": { "UntestedMethods": 0 } } }""",
        "ExperimentConfig.CandidateGaps.UntestedMethods has to be at least 1")]
    [InlineData(RunMode.Experiment, """{ "ExperimentConfig": { "CandidateGaps": { "CoverageMethods": 5, "UntestedMethods": 5 } } }""",
        "ExperimentConfig.CandidateGaps.MutationMethods isn't. Set both, or neither")]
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
