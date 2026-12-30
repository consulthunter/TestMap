using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Services.TestGeneration.Tasks;

namespace TestMap.Services.Experiment.Execution;

public static class GenerationProfileResolver
{
    public static GenerationProfile ResolveBaseProfile(
        GenerationConfig config, string modelName, TaskCatalog tasks)
    {
        return new GenerationProfile
        {
            Objective = config.Objective,
            Provider = config.Provider,
            ModelName = modelName,
            Approach = config.Strategy,
            MetricsPath = config.Strategy == TestGenerationApproach.Naive ? null : config.MetricsPath,
            Executor = tasks.Get(config.Objective).Executor,
            BudgetMode = config.BudgetMode,
            ContextMode = config.ContextMode,
            Steps = Clone(config.Steps, config.Steps.VariantId),
            Temperature = config.Temperature,
            StepErrorRetries = Math.Max(0, config.StepErrorRetries),
            StepRetryDelayMs = Math.Max(0, config.StepRetryDelayMs)
        };
    }

    public static GenerationProfile ResolveEffectiveProfile(
        GenerationConfig generationConfig,
        ExperimentConfig experimentConfig,
        GenerationExperimentMatrixItem matrixItem,
        TaskCatalog tasks)
    {
        var profile = ResolveBaseProfile(generationConfig, matrixItem.ModelName, tasks);

        profile.Objective = experimentConfig.Objective;
        profile.Provider = matrixItem.Provider;
        profile.ModelName = matrixItem.ModelName;
        profile.Approach = matrixItem.Approach;
        profile.MetricsPath = matrixItem.MetricsPath;
        profile.Executor = tasks.Get(experimentConfig.Objective).Executor;
        profile.BudgetMode = matrixItem.BudgetMode;
        profile.ContextMode = matrixItem.ContextMode;
        profile.Steps = Clone(matrixItem.Steps, matrixItem.Steps.VariantId);
        profile.Temperature = matrixItem.Temperature;
        profile.StepErrorRetries = Math.Max(0, experimentConfig.StepErrorRetries);
        profile.StepRetryDelayMs = Math.Max(0, experimentConfig.StepRetryDelayMs);

        return profile;
    }

    private static GenerationStepConfig Clone(GenerationStepConfig steps, string variantId)
    {
        return new GenerationStepConfig
        {
            VariantId = variantId,
            EnableRoslynValidation = steps.EnableRoslynValidation,
            EnableScenario = steps.EnableScenario,
            EnableMethodName = steps.EnableMethodName,
            EnableArrangePlan = steps.EnableArrangePlan,
            EnableInputPlan = steps.EnableInputPlan,
            EnableActionPlan = steps.EnableActionPlan,
            EnableAssertionPlan = steps.EnableAssertionPlan,
            EnableFinalTest = steps.EnableFinalTest
        };
    }
}
