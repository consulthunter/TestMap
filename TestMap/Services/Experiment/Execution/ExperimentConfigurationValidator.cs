using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Experiment;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Services.Tasks;

namespace TestMap.Services.Experiment.Execution;

public static class ExperimentConfigurationValidator
{
    /// <returns>The task that the experiment is about.</returns>
    public static ITaskDefinition ValidateMatrixSettings(ExperimentConfig config, TaskCatalog? tasks = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        var task = (tasks ?? TaskCatalog.BuiltIn).ForExperiment(config);
        RequireApproaches(task, config.Approaches ?? []);

        if (config.Approaches == null || config.Approaches.Count == 0)
            throw new InvalidOperationException("ExperimentConfig.Approaches must contain at least one approach.");

        if (config.BudgetModes == null || config.BudgetModes.Count == 0)
            throw new InvalidOperationException("ExperimentConfig.BudgetModes must contain at least one budget mode.");

        if (config.ContextModes == null || config.ContextModes.Count == 0)
            throw new InvalidOperationException("ExperimentConfig.ContextModes must contain at least one context mode.");

        if (config.Approaches.Any(x => x == TestGenerationApproach.MetricsDriven) &&
            (config.MetricsPaths == null || config.MetricsPaths.Count == 0))
            throw new InvalidOperationException(
                "ExperimentConfig.MetricsPaths must contain at least one path when MetricsDriven is in Approaches.");

        ValidateLlmArms(config);

        if (config.Resume.Enabled && config.Resume.RewriteResultsFileOnResume)
            throw new InvalidOperationException(
                "Experiment resume uses append-only results. Set ExperimentConfig.Resume.RewriteResultsFileOnResume to false.");

        if (config.CandidateCohort.Mode != CandidateCohortMode.Disabled &&
            string.IsNullOrWhiteSpace(config.CandidateCohort.Id))
            throw new InvalidOperationException(
                "ExperimentConfig.CandidateCohort.Id is required when candidate cohort mode is create or reuse.");

        if (config.CandidateCohort.Mode != CandidateCohortMode.Disabled &&
            (config.CandidateCohort.Id!.Trim() is "." or ".." ||
             config.CandidateCohort.Id.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0))
            throw new InvalidOperationException(
                $"ExperimentConfig.CandidateCohort.Id '{config.CandidateCohort.Id}' can't be the name of a folder, " +
                "which the saved list needs. Use letters, digits, '-', '_' and '.'.");

        if (config.CandidateCohort.Mode == CandidateCohortMode.Reuse &&
            config.CandidateCohort.RandomSeed.HasValue)
            throw new InvalidOperationException(
                "ExperimentConfig.CandidateCohort.RandomSeed has no meaning in reuse mode, because the saved list has the order. Remove it.");

        return task;
    }

    /// <summary>
    /// The prompt for one step has no planning steps in it. Leaving one of them out would give the same prompt again under
    /// another name, and pay for it.
    /// </summary>
    public static void ValidateStepAblation(StepAblationConfig ablation, GenerationStepConfig steps)
    {
        var planning = ablation.Steps
            .Where(x => x is not (GenerationStepType.RoslynValidation or GenerationStepType.FinalTest)).Distinct().ToList();
        if (ablation.Enabled && !steps.EnableSpeculativePlanning && planning.Count > 0)
            throw new InvalidOperationException(
                $"ExperimentConfig.StepAblation leaves out {string.Join(", ", planning)}, and GenerationConfig.Steps has " +
                "EnableSpeculativePlanning false, so no attempt has these steps. Set EnableSpeculativePlanning to true, or " +
                "switch StepAblation off.");
    }

    /// <summary>
    /// Arms are optional, but once declared they own provider selection outright. Everything here
    /// fails the run at startup rather than part-way through a sweep.
    /// </summary>
    private static void ValidateLlmArms(ExperimentConfig config)
    {
        if (config.LlmArms == null || config.LlmArms.Count == 0)
            return;

        if (config.IncludeProviders is { Count: > 0 })
            throw new InvalidOperationException(
                "ExperimentConfig.LlmArms replaces IncludeProviders. Remove IncludeProviders, or drop LlmArms " +
                "and keep one model per provider.");

        if (!string.IsNullOrWhiteSpace(config.PreferredProvider))
            throw new InvalidOperationException(
                "ExperimentConfig.PreferredProvider has no meaning alongside LlmArms; arms run in the order " +
                "they are declared. Remove PreferredProvider.");

        foreach (var arm in config.LlmArms)
            if (string.IsNullOrWhiteSpace(arm.Id))
                throw new InvalidOperationException("Every ExperimentConfig.LlmArms entry requires a non-empty Id.");

        var duplicateId = config.LlmArms
            .GroupBy(x => x.Id.Trim(), StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(x => x.Count() > 1);
        if (duplicateId != null)
            throw new InvalidOperationException(
                $"ExperimentConfig.LlmArms contains more than one arm with Id '{duplicateId.Key}'. " +
                "Arm ids identify results and must be unique.");

        // Two arms resolving to the same provider, model and endpoint would produce identical
        // attempts under different names, which silently double the run and skew any per-arm rate.
        var duplicateTarget = config.LlmArms
            .GroupBy(
                x => string.Join(
                    "|",
                    x.Provider?.ToString() ?? "default",
                    x.Model?.Trim() ?? string.Empty,
                    x.Endpoint?.Trim() ?? string.Empty),
                StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(x => x.Count() > 1);
        if (duplicateTarget != null)
            throw new InvalidOperationException(
                "ExperimentConfig.LlmArms contains arms that resolve to the same provider, model and endpoint: " +
                $"{string.Join(", ", duplicateTarget.Select(x => x.Id))}. Give them different models or remove one.");
    }

    public static void ValidateGenerationConfig(
        ITaskDefinition task,
        TestGenerationApproach approach,
        TestActionExecutorMode configuredExecutor)
    {
        if (configuredExecutor != task.MayChange.Executor)
            throw new InvalidOperationException(
                $"The task '{task.Name}' needs the executor '{task.MayChange.Executor}', and the config has " +
                $"'{configuredExecutor}'.");

        RequireApproaches(task, [approach]);
    }

    private static void RequireApproaches(ITaskDefinition task, IEnumerable<TestGenerationApproach> approaches)
    {
        foreach (var approach in approaches)
            if (!task.MayChange.Approaches.Contains(approach))
                throw new InvalidOperationException(
                    $"The approach '{approach}' can't be used for the task '{task.Name}'.");
    }
}
