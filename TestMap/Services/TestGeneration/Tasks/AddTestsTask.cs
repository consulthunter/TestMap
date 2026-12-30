using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Rules;

namespace TestMap.Services.TestGeneration.Tasks;

/// <summary>Adding tests for a method, the first task.</summary>
public static class AddTestsTask
{
    public static TaskDefinition Definition { get; } = new()
    {
        Name = TestGenerationObjective.TestSuiteExpansion,
        Target = TaskTargetKind.Method,
        SelectionSettings = new HashSet<string>
        {
            Tasks.SelectionSettings.Strategy, Tasks.SelectionSettings.MinCoverage, Tasks.SelectionSettings.MaxCoverage
        },
        Approaches = new HashSet<TestGenerationApproach>
        {
            TestGenerationApproach.Naive, TestGenerationApproach.MetricsDriven
        },
        Executor = TestActionExecutorMode.BasicExtension,
        Instructions =
        [
            "Task: add or extend tests for the target method. Keep changes focused.",
            "Do not remove existing tests. Avoid unrelated production changes."
        ],
        Constraints =
        [
            "Add or extend tests only.",
            "Do not remove or modify existing tests.",
            "Do not change production code unless necessary to fix a clear defect.",
            "Avoid unrelated formatting or project-file churn."
        ],
        Reached = Reached,
        RejectionReason = OutcomeRules.RejectionReason
    };

    [Rule(RuleGroup.Tasks, 1, "add-tests", "`TestSuiteExpansion`: what is adding tests, and when did it succeed?",
        Steps =
        [
            "**It works on** a method.",
            "**A method can be chosen** by the rules [eligible-method](#eligible-method) and [method-order](#method-order).",
            "**An attempt may** add or extend tests. A model's answer is added to the test class, so it can't change anything " +
            "else. An agent is told not to change existing tests, and the files that it changed are counted.",
            "**It succeeded** when every test passes, and coverage or the mutation score got better, as [impact](#impact) says."
        ],
        Notes =
        [
            "A config names it as `Objective`, in `ExperimentConfig` and in `GenerationConfig`. It is the default in both.",
            "It can use `CandidateSelectionStrategy`, `MinCoverageThreshold` and `MaxCoverageThreshold`."
        ],
        Recorded = "`experiment_runs.objective`, `candidate_inventory.objective` and `experiment_matrix_work_items.objective`")]
    public static bool? Reached(TaskMeasurement measured)
    {
        var impact = EvaluationImpactPolicy.Evaluate(true, measured.CoverageDelta, measured.MutationScoreDelta);
        return impact.ImpactEvaluable ? impact.MetricImproved : null;
    }
}
