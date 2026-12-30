using System.Text.Json;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Services.Configuration;
using TestMap.Services.Experiment.Execution;
using TestMap.Services.TestGeneration.Tasks;

namespace TestMap.UnitTests.TestGeneration.Tasks;

public sealed class TaskCatalogTests
{
    /// <summary>Configs from before tasks had definitions have the second spelling.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("TestSuiteExpansion")]
    [InlineData("test-suite-expansion")]
    [InlineData(" testsuiteexpansion ")]
    public void Get_AnySpellingOfAConfig_FindsTheTask(string name)
    {
        Assert.Same(AddTestsTask.Definition, TaskCatalog.BuiltIn.Get(name));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("repair-tests")]
    [InlineData("")]
    [InlineData(null)]
    public void UnknownTask_IsRefusedWithTheNamesThatThereAre(string? name)
    {
        var inExperiment = Assert.Throws<InvalidOperationException>(
            () => ExperimentConfigurationValidator.ValidateMatrixSettings(
                new ExperimentConfig { Objective = name! }, TaskCatalog.BuiltIn));
        var inGenerateTests = Assert.Throws<InvalidOperationException>(
            () => ExperimentConfigurationValidator.ValidateGenerationConfig(
                name!, TestGenerationApproach.MetricsDriven, TestActionExecutorMode.BasicExtension,
                new ExperimentConfig(), TaskCatalog.BuiltIn));

        Assert.Equal($"There is no task '{name}'. Objective can be: TestSuiteExpansion.", inExperiment.Message);
        Assert.Equal(inExperiment.Message, inGenerateTests.Message);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("{}")]
    [InlineData("""{"Objective": "test-suite-expansion"}""")]
    public void Config_WithoutATaskOrWithTheOldSpelling_AddsTests(string json)
    {
        var options = ConfigJsonSerializer.CreateOptions();

        var experiment = JsonSerializer.Deserialize<ExperimentConfig>(json, options)!;
        var generation = JsonSerializer.Deserialize<GenerationConfig>(json, options)!;

        Assert.Same(AddTestsTask.Definition, TaskCatalog.BuiltIn.Get(experiment.Objective));
        Assert.Same(AddTestsTask.Definition, TaskCatalog.BuiltIn.Get(generation.Objective));
        ExperimentConfigurationValidator.ValidateMatrixSettings(experiment, TaskCatalog.BuiltIn);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(TaskUse.Experiments, TaskUse.GenerateTests, "only for experiments")]
    [InlineData(TaskUse.GenerateTests, TaskUse.Experiments, "only for generate-tests")]
    [InlineData(TaskUse.Both, TaskUse.GenerateTests, null)]
    public void Require_TaskThatIsNotForThis_IsRefused(TaskUse can, TaskUse wanted, string? expected)
    {
        var catalog = new TaskCatalog([AddTestsTask.Definition, MadeUpTask.Create(can)]);

        var error = Record.Exception(() => catalog.Require(MadeUpTask.Name, wanted, [], new ExperimentConfig()));

        if (expected == null) Assert.Null(error);
        else Assert.Contains(expected, Assert.IsType<InvalidOperationException>(error).Message);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ValidateGenerationConfig_TaskOnlyForExperiments_IsRefused()
    {
        var error = Assert.Throws<InvalidOperationException>(() => ExperimentConfigurationValidator.ValidateGenerationConfig(
            MadeUpTask.Name, TestGenerationApproach.Naive, TestActionExecutorMode.BasicExtension,
            new ExperimentConfig(), MadeUpTask.Catalog));

        Assert.Equal($"The task '{MadeUpTask.Name}' is only for experiments, so generate-tests can't use it.", error.Message);
    }

    /// <summary>A setting without a meaning would otherwise look as if it had worked.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void ValidateMatrixSettings_SettingThatTheTaskCannotUse_IsRefused()
    {
        var config = new ExperimentConfig
        {
            Objective = MadeUpTask.Name, Approaches = [TestGenerationApproach.Naive], MaxCoverageThreshold = 0.5,
            CandidateSelectionStrategy = TargetSelectionStrategy.Existing
        };

        var error = Assert.Throws<InvalidOperationException>(
            () => ExperimentConfigurationValidator.ValidateMatrixSettings(config, MadeUpTask.Catalog));

        Assert.Contains("can't use CandidateSelectionStrategy, MaxCoverageThreshold.", error.Message);
        config.Objective = AddTestsTask.Definition.Name;
        ExperimentConfigurationValidator.ValidateMatrixSettings(config, MadeUpTask.Catalog);
    }

    /// <summary>Before a run starts, each command looks only at its own task.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(RunMode.Experiment, "other", "TestSuiteExpansion", "There is no task 'other'")]
    [InlineData(RunMode.Experiment, "TestSuiteExpansion", "other", null)]
    [InlineData(RunMode.GenerateTests, "TestSuiteExpansion", "other", "There is no task 'other'")]
    [InlineData(RunMode.GenerateTests, "TestSuiteExpansion", MadeUpTask.Name, "is only for experiments")]
    [InlineData(RunMode.GenerateTests, "other", "TestSuiteExpansion", null)]
    [InlineData(RunMode.CollectTests, "other", "other", null)]
    public void RequireConfigured_ChecksTheTaskOfTheCommand(
        RunMode mode, string ofExperiments, string ofGenerateTests, string? expected)
    {
        var config = new TestMapConfig();
        config.ExperimentConfig.Objective = ofExperiments;
        config.TestingConfig.GenerationConfig.Objective = ofGenerateTests;

        var error = Record.Exception(() => MadeUpTask.Catalog.RequireConfigured(config, mode));

        if (expected == null) Assert.Null(error);
        else Assert.Contains(expected, Assert.IsType<InvalidOperationException>(error).Message);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(TestGenerationApproach.Naive, true)]
    [InlineData(TestGenerationApproach.MetricsDriven, true)]
    [InlineData(TestGenerationApproach.ActionAware, false)]
    public void Require_ApproachOfAddingTests(TestGenerationApproach approach, bool supported)
    {
        var error = Record.Exception(() => TaskCatalog.BuiltIn.Require(
            AddTestsTask.Definition.Name, TaskUse.Both, [approach], new ExperimentConfig()));

        Assert.Equal(supported, error == null);
    }

    /// <summary>Adding tests succeeds as before there were tasks.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(0.0101, 0.0)]
    [InlineData(0.0, 1.01)]
    [InlineData(0.0, 0.0)]
    [InlineData(-0.2, null)]
    [InlineData(null, 5.0)]
    [InlineData(null, null)]
    public void AddTests_JudgesAsTheImpactRule(double? coverage, double? mutation)
    {
        foreach (var passes in new[] { true, false })
            Assert.Equal(
                EvaluationImpactPolicy.Evaluate(passes, coverage, mutation),
                AddTestsTask.Definition.Judge(passes, coverage, mutation));
    }
}
