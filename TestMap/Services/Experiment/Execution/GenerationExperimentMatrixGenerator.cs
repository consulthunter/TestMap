using TestMap.Models.Configuration;
using TestMap.Models.Configuration.AiProviders;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Services.TestGeneration.Tasks;

namespace TestMap.Services.Experiment.Execution;

public sealed class GenerationExperimentMatrixGenerator : IGenerationExperimentMatrixGenerator
{
    private readonly TestMapConfig _testMapConfig;
    private readonly IStepAblationVariantGenerator _stepAblationVariantGenerator;
    private readonly TaskCatalog _tasks;

    public GenerationExperimentMatrixGenerator(
        TestMapConfig testMapConfig,
        IStepAblationVariantGenerator stepAblationVariantGenerator,
        TaskCatalog tasks)
    {
        _testMapConfig = testMapConfig;
        _stepAblationVariantGenerator = stepAblationVariantGenerator;
        _tasks = tasks;
    }

    public GenerationExperimentMatrix Generate(
        ExperimentConfig config,
        IReadOnlyList<AiProvider> providers)
    {
        return Generate(
            config,
            providers.Distinct().Select(x => GenerationLlmArm.ForProvider(x, ResolveModelName(x))).ToList());
    }

    public GenerationExperimentMatrix Generate(
        ExperimentConfig config,
        IReadOnlyList<GenerationLlmArm> arms)
    {
        var contextModes = GetContextModes(config);
        var stepVariants = _stepAblationVariantGenerator.Generate(
            config.StepAblation,
            _testMapConfig.TestingConfig.GenerationConfig.Steps);

        var approaches = config.Approaches.Distinct().ToList();
        var budgetModes = config.BudgetModes.Count > 0
            ? config.BudgetModes.Distinct().ToList()
            : [GenerationBudgetMode.PassAt1];

        var items = new List<GenerationExperimentMatrixItem>();

        foreach (var arm in arms)
        foreach (var approach in approaches)
        foreach (var metricsPath in GetMetricsPaths(config, approach))
        foreach (var contextMode in contextModes)
        foreach (var budgetMode in budgetModes)
        foreach (var steps in stepVariants.Variants)
        {
            var modelName = string.IsNullOrWhiteSpace(arm.ModelName)
                ? ResolveModelName(arm.Provider)
                : arm.ModelName;

            // The arm id leads the variant id. For a config without an explicit LlmArms list the id
            // is the provider name, so those configs keep producing exactly the variant ids they
            // did before arms existed.
            var variantId = string.Join(
                "__",
                arm.Id,
                approach,
                metricsPath?.ToString() ?? "NoMetrics",
                contextMode,
                budgetMode,
                steps.VariantId);

            items.Add(new GenerationExperimentMatrixItem
            {
                VariantId = variantId,
                ArmId = arm.Id,
                Provider = arm.Provider,
                ModelName = modelName,
                Endpoint = arm.Endpoint,
                Approach = approach,
                MetricsPath = metricsPath,
                ContextMode = contextMode,
                BudgetMode = budgetMode,
                Steps = steps,
                Temperature = config.Temperature,
                EffectiveProfile = GenerationProfileResolver.ResolveEffectiveProfile(
                    _testMapConfig.TestingConfig.GenerationConfig,
                    config,
                    new GenerationExperimentMatrixItem
                    {
                        VariantId = variantId,
                        ArmId = arm.Id,
                        Provider = arm.Provider,
                        ModelName = modelName,
                        Endpoint = arm.Endpoint,
                        Approach = approach,
                        MetricsPath = metricsPath,
                        ContextMode = contextMode,
                        BudgetMode = budgetMode,
                        Steps = steps,
                        Temperature = config.Temperature
                    },
                    _tasks)
            });
        }

        return new GenerationExperimentMatrix
        {
            Items = items
        };
    }

    private string ResolveModelName(AiProvider provider)
    {
        return _testMapConfig.AiProviderConfig.GetProviderConfig(provider)?.Model ?? string.Empty;
    }

    private static IReadOnlyList<GenerationContextMode> GetContextModes(
        ExperimentConfig config)
    {
        if (config.CompareHistoryModes)
        {
            return [GenerationContextMode.NoHistory, GenerationContextMode.ChainedHistory];
        }

        return config.ContextModes.Count > 0
            ? config.ContextModes.Distinct().ToList()
            : [GenerationContextMode.ChainedHistory];
    }

    private static IReadOnlyList<MetricsDrivenPath?> GetMetricsPaths(
        ExperimentConfig config,
        TestGenerationApproach approach)
    {
        if (approach == TestGenerationApproach.Naive)
        {
            return [null];
        }

        if (approach == TestGenerationApproach.MetricsDriven)
        {
            return config.MetricsPaths.Count > 0
                ? config.MetricsPaths.Distinct().Cast<MetricsDrivenPath?>().ToList()
                : [MetricsDrivenPath.CoverageAndMutation];
        }

        return [config.MetricsPaths.FirstOrDefault()];
    }
}
