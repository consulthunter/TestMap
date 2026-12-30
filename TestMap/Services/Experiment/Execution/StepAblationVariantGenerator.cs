using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;

namespace TestMap.Services.Experiment.Execution;

public sealed class StepAblationVariantGenerator : IStepAblationVariantGenerator
{
    public StepAblationVariantGenerationResult Generate(StepAblationConfig config, GenerationStepConfig baselineSteps)
    {
        if (!config.Enabled)
        {
            return new StepAblationVariantGenerationResult
            {
                Variants = [baselineSteps.Copy("baseline")]
            };
        }

        var variants = new List<GenerationStepConfig>();
        var ablatedSteps = config.Steps.Distinct().ToList();

        if (config.IncludeBaseline)
        {
            variants.Add(baselineSteps.Copy("baseline"));
        }

        var combinationCount = 1 << ablatedSteps.Count;
        for (var mask = 1; mask < combinationCount; mask++)
        {
            var disabledSteps = ablatedSteps
                .Where((_, index) => (mask & (1 << index)) != 0)
                .ToList();

            if (!config.IncludeAllDisabled && disabledSteps.Count == ablatedSteps.Count)
            {
                continue;
            }

            variants.Add(CreateVariant(baselineSteps, disabledSteps));
        }

        var maxVariants = Math.Max(1, config.MaxVariants);
        if (variants.Count > maxVariants)
        {
            variants = variants.Take(maxVariants).ToList();
        }

        return new StepAblationVariantGenerationResult
        {
            Variants = variants
        };
    }

    private static GenerationStepConfig CreateVariant(
        GenerationStepConfig baselineSteps,
        IReadOnlyList<GenerationStepType> disabledSteps)
    {
        var variant = baselineSteps.Copy(
            "ablated-" + string.Join("-", disabledSteps.Select(x => x.ToString())));

        foreach (var step in disabledSteps)
        {
            switch (step)
            {
                case GenerationStepType.RoslynValidation:
                    variant.EnableRoslynValidation = false;
                    break;
                case GenerationStepType.Scenario:
                    variant.EnableScenario = false;
                    break;
                case GenerationStepType.MethodName:
                    variant.EnableMethodName = false;
                    break;
                case GenerationStepType.ArrangePlan:
                    variant.EnableArrangePlan = false;
                    break;
                case GenerationStepType.InputPlan:
                    variant.EnableInputPlan = false;
                    break;
                case GenerationStepType.ActionPlan:
                    variant.EnableActionPlan = false;
                    break;
                case GenerationStepType.AssertionPlan:
                    variant.EnableAssertionPlan = false;
                    break;
                case GenerationStepType.FinalTest:
                    variant.EnableFinalTest = false;
                    break;
            }
        }

        return variant;
    }
}
