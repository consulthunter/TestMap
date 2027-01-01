using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Rules;
using TestMap.Services.TestGeneration.Patches;

namespace TestMap.Services.Tasks;

/// <summary>Adds tests for a method whose own tests leave something open.</summary>
public sealed class AddTestsTask : ITaskDefinition
{
    public string Name => TaskNames.AddTests;
    public int Version => 3;

    public TaskDescription Description { get; } = new(
        "Write a test for a method that its existing tests don't check completely, or the first test of one that has none.",
        "A method that [candidate-method](#candidate-method) looks at, that has a [gap](#gap) or, when the config asks for it, " +
        "is [untested](#untested-method), and that [eligible-method](#eligible-method) lets through.",
        "Tests: new ones, or more in an existing test class. A model's answer can only add. An agent is told not to remove " +
        "tests or change unrelated production code, and nothing stops it: the results count the production files it changed.",
        "Every test passes, and coverage or the mutation score got better: [outcome](#outcome) in an experiment, and " +
        "[acceptance](#acceptance) in `generate-tests`.");

    public SubjectKind WorksOn => SubjectKind.Method;
    public bool OnlyInExperiments => false;

    public IReadOnlySet<CandidateSetting> CandidateSettings { get; } = new HashSet<CandidateSetting>
    {
        CandidateSetting.SelectionStrategy, CandidateSetting.CoverageThreshold, CandidateSetting.Gaps
    };

    public TaskChanges MayChange { get; } = new(
        TestActionExecutorMode.BasicExtension,
        new HashSet<TestGenerationApproach> { TestGenerationApproach.Naive, TestGenerationApproach.MetricsDriven },
        "add or extend tests for the target method. Keep changes focused.",
        "Do not remove existing tests. Avoid unrelated production changes.",
        [
            "Add or extend tests only.",
            "Do not remove or modify existing tests.",
            "Do not change production code unless necessary to fix a clear defect.",
            "Avoid unrelated formatting or project-file churn."
        ]);

    public string NotFoundReason => "neither its coverage nor its mutants were measured, or it is test code.";

    public async Task<IReadOnlyList<CandidateMethod>> FindCandidatesAsync(
        CandidateSearch search, CancellationToken cancellationToken = default)
    {
        return await search.Methods.SelectAsync(search.Config, cancellationToken);
    }

    public string IneligibilityReason(CandidateFacts candidate)
    {
        if (candidate.Candidate.GapGroup == GapGroup.Untested)
            return SelectionRules.UntestedIneligibilityReason(
                candidate.Gaps.UntestedMethods != null, candidate.BaselineRunId, candidate.FirstTestProblem);

        // It was looked at because no test reaches it, and then one turned out to be linked to it.
        if (candidate.Candidate is { GapGroup: null, Gaps: { } gaps })
            return SelectionRules.NoGapReason(gaps, candidate.Gaps.Kinds);

        return SelectionRules.IneligibilityReason(
            candidate.HasExistingTest, candidate.BaselineRunId, candidate.ExistingTestOutcome);
    }

    public TaskVerdict Judge(AttemptEvidence attempt)
    {
        return OutcomeRules.Outcome(attempt);
    }

    public string? RejectionReason(AttemptEvidence attempt, TestAcceptanceConfig config)
    {
        return OutcomeRules.RejectionReason(attempt, config);
    }
}
