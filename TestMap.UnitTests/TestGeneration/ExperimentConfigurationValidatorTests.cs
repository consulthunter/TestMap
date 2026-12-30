using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Experiment;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Services.Experiment.Execution;
using TestMap.Services.TestGeneration.Tasks;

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
            () => ExperimentConfigurationValidator.ValidateMatrixSettings(config, TaskCatalog.BuiltIn));

        Assert.Contains("Approaches", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ValidateMatrixSettings_RejectsResumeRewrite()
    {
        var config = ValidExperimentConfig();
        config.Resume.RewriteResultsFileOnResume = true;

        var ex = Assert.Throws<InvalidOperationException>(
            () => ExperimentConfigurationValidator.ValidateMatrixSettings(config, TaskCatalog.BuiltIn));

        Assert.Contains("append-only", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ValidateGenerationConfig_RejectsActionAwareForTestSuiteExpansion()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => ExperimentConfigurationValidator.ValidateGenerationConfig(
                TestGenerationObjective.TestSuiteExpansion,
                TestGenerationApproach.ActionAware,
                TestActionExecutorMode.BasicExtension,
                new ExperimentConfig(),
                TaskCatalog.BuiltIn));

        Assert.Contains("not supported", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ValidateGenerationConfig_RejectsConfiguredActionAwareExecutorForTestSuiteExpansion()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => ExperimentConfigurationValidator.ValidateGenerationConfig(
                TestGenerationObjective.TestSuiteExpansion,
                TestGenerationApproach.MetricsDriven,
                TestActionExecutorMode.ActionAware,
                new ExperimentConfig(),
                TaskCatalog.BuiltIn));

        Assert.Contains("requires executor", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ValidateGenerationConfig_AllowsMetricsDrivenBasicExecutorForTestSuiteExpansion()
    {
        ExperimentConfigurationValidator.ValidateGenerationConfig(
            TestGenerationObjective.TestSuiteExpansion,
            TestGenerationApproach.MetricsDriven,
            TestActionExecutorMode.BasicExtension,
                new ExperimentConfig(),
                TaskCatalog.BuiltIn);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ValidateMatrixSettings_CohortModeRequiresId()
    {
        var config = ValidExperimentConfig();
        config.CandidateCohort.Mode = CandidateCohortMode.Create;

        var exception = Assert.Throws<InvalidOperationException>(
            () => ExperimentConfigurationValidator.ValidateMatrixSettings(config, TaskCatalog.BuiltIn));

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

        var validate = () => ExperimentConfigurationValidator.ValidateMatrixSettings(config, TaskCatalog.BuiltIn);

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
            () => ExperimentConfigurationValidator.ValidateMatrixSettings(config, TaskCatalog.BuiltIn));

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
