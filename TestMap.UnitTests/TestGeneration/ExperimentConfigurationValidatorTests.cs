using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Experiment;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Services.Experiment.Execution;
using TestMap.Services.Tasks;

namespace TestMap.UnitTests.TestGeneration;

public sealed class ExperimentConfigurationValidatorTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public void ValidateMatrixSettings_RejectsEmptyApproaches()
    {
        var config = ValidExperimentConfig();
        config.Approaches = [];

        var ex = Assert.Throws<InvalidOperationException>(
            () => ExperimentConfigurationValidator.ValidateMatrixSettings(config));

        Assert.Contains("Approaches", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ValidateMatrixSettings_RejectsResumeRewrite()
    {
        var config = ValidExperimentConfig();
        config.Resume.RewriteResultsFileOnResume = true;

        var ex = Assert.Throws<InvalidOperationException>(
            () => ExperimentConfigurationValidator.ValidateMatrixSettings(config));

        Assert.Contains("append-only", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(true, false, GenerationStepType.Scenario, true)]
    [InlineData(true, true, GenerationStepType.Scenario, false)]
    [InlineData(false, false, GenerationStepType.Scenario, false)]
    [InlineData(true, false, GenerationStepType.RoslynValidation, false)]
    public void ValidateStepAblation_RejectsVariantsWithTheSamePrompt(
        bool ablation, bool planning, GenerationStepType step, bool rejected)
    {
        var ex = Record.Exception(() => ExperimentConfigurationValidator.ValidateStepAblation(
            new StepAblationConfig { Enabled = ablation, Steps = [step] },
            new GenerationStepConfig { EnableSpeculativePlanning = planning }));

        Assert.Equal(rejected, ex is InvalidOperationException);
        if (rejected) Assert.Contains("EnableSpeculativePlanning", ex!.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ValidateGenerationConfig_RejectsActionAwareForAddingTests()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => ExperimentConfigurationValidator.ValidateGenerationConfig(
                new AddTestsTask(),
                TestGenerationApproach.ActionAware,
                TestActionExecutorMode.BasicExtension));

        Assert.Contains("can't be used for the task 'add-tests'", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ValidateGenerationConfig_RejectsConfiguredActionAwareExecutorForAddingTests()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => ExperimentConfigurationValidator.ValidateGenerationConfig(
                new AddTestsTask(),
                TestGenerationApproach.MetricsDriven,
                TestActionExecutorMode.ActionAware));

        Assert.Contains("needs the executor", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ValidateGenerationConfig_AllowsMetricsDrivenBasicExecutorForAddingTests()
    {
        ExperimentConfigurationValidator.ValidateGenerationConfig(
            new AddTestsTask(),
            TestGenerationApproach.MetricsDriven,
            TestActionExecutorMode.BasicExtension);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ValidateMatrixSettings_CohortModeRequiresId()
    {
        var config = ValidExperimentConfig();
        config.CandidateCohort.Mode = CandidateCohortMode.Create;

        var exception = Assert.Throws<InvalidOperationException>(
            () => ExperimentConfigurationValidator.ValidateMatrixSettings(config));

        Assert.Contains("CandidateCohort.Id", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>The id is the name of the list's folder.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("study-2026_a.1", true)]
    [InlineData("../other", false)]
    [InlineData("a:b", false)]
    [InlineData("..", false)]
    public void ValidateMatrixSettings_CohortIdHasToBeAFolderName(string id, bool allowed)
    {
        var config = ValidExperimentConfig();
        config.CandidateCohort = new CandidateCohortConfig { Id = id, Mode = CandidateCohortMode.Create };

        var validate = () => ExperimentConfigurationValidator.ValidateMatrixSettings(config);

        if (allowed) validate();
        else Assert.Contains("name of a folder", Assert.Throws<InvalidOperationException>(validate).Message);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ValidateMatrixSettings_ReuseRejectsSeedOverride()
    {
        var config = ValidExperimentConfig();
        config.CandidateCohort = new CandidateCohortConfig
        {
            Id = "cohort-a",
            Mode = CandidateCohortMode.Reuse,
            RandomSeed = 42
        };

        var exception = Assert.Throws<InvalidOperationException>(
            () => ExperimentConfigurationValidator.ValidateMatrixSettings(config));

        Assert.Contains("the saved list has the order", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static ExperimentConfig ValidExperimentConfig()
    {
        return new ExperimentConfig
        {
            Approaches = [TestGenerationApproach.MetricsDriven],
            MetricsPaths = [MetricsDrivenPath.CoverageAndMutation],
            BudgetModes = [GenerationBudgetMode.PassAt1],
            ContextModes = [GenerationContextMode.ChainedHistory]
        };
    }
}
