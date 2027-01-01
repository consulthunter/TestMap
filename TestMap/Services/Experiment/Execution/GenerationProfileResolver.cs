using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Services.Tasks;

namespace TestMap.Services.Experiment.Execution;

public static class GenerationProfileResolver
{
    public static GenerationProfile ResolveBaseProfile(
        GenerationConfig config, string modelName = "", TaskCatalog? tasks = null)
    {
        var task = (tasks ?? TaskCatalog.BuiltIn).Get(config.Task);
        return new GenerationProfile
        {
            Task = task.Name,
            Provider = config.Provider,
            ModelName = modelName,
            Approach = config.Strategy,
            MetricsPath = config.Strategy == TestGenerationApproach.Naive ? null : config.MetricsPath,
            Executor = task.MayChange.Executor,
            BudgetMode = config.BudgetMode,
            ContextMode = config.ContextMode,
            Steps = config.Steps.Copy(config.Steps.VariantId),
            ShowScoresInRepairs = config.ShowScoresInRepairs ?? true,
            Temperature = config.Temperature,
            StepErrorRetries = Math.Max(0, config.StepErrorRetries),
            StepRetryDelayMs = Math.Max(0, config.StepRetryDelayMs)
        };
    }

    public static GenerationProfile ResolveEffectiveProfile(
        GenerationConfig generationConfig,
        ExperimentConfig experimentConfig,
        GenerationExperimentMatrixItem matrixItem,
        TaskCatalog? tasks = null)
    {
        var task = (tasks ?? TaskCatalog.BuiltIn).Get(experimentConfig.Task);
        var profile = ResolveBaseProfile(generationConfig, matrixItem.ModelName, tasks);

        profile.Task = task.Name;
        profile.Provider = matrixItem.Provider;
        profile.ModelName = matrixItem.ModelName;
        profile.Approach = matrixItem.Approach;
        profile.MetricsPath = matrixItem.MetricsPath;
        profile.Executor = task.MayChange.Executor;
        profile.BudgetMode = matrixItem.BudgetMode;
        profile.ContextMode = matrixItem.ContextMode;
        profile.Steps = matrixItem.Steps.Copy(matrixItem.Steps.VariantId);
        profile.ShowScoresInRepairs = generationConfig.ShowScoresInRepairs ?? false;
        profile.Temperature = matrixItem.Temperature;
        profile.StepErrorRetries = Math.Max(0, experimentConfig.StepErrorRetries);
        profile.StepRetryDelayMs = Math.Max(0, experimentConfig.StepRetryDelayMs);

        return profile;
    }
}
