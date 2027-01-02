using TestMap.Rules;

namespace TestMap.Models.Experiment;

public static class EvaluationImpactPolicy
{
    public const string Version = "1.0";
    public const double CoverageNoiseFloor = 0.01;
    public const double MutationNoiseFloor = 1.0;

    [Rule(RuleGroup.Outcome, 6, "impact", "When did a test make something better?",
        Steps =
        [
            "**Coverage** of the method went up by at least 0.01, which is one percentage point.",
            "**The mutation score** went up by at least 1 percentage point.",
            "Either one is enough. A value that wasn't measured before or after doesn't count, and isn't zero."
        ],
        Notes =
        [
            "The attempt is compared with the baseline of the same method.",
            "These limits have a version of their own, which the result files call `measurement_policy_version`."
        ],
        Recorded = "`attempts`: the scores before and after, whose difference is the change")]
    public static EvaluationImpactDecision Evaluate(
        bool validatedSuccess,
        double? coverageDelta,
        double? mutationScoreDelta)
    {
        var coverageEvaluable = coverageDelta.HasValue;
        var mutationEvaluable = mutationScoreDelta.HasValue;
        var impactEvaluable = coverageEvaluable || mutationEvaluable;
        var coverageImproved = coverageDelta is >= CoverageNoiseFloor;
        var mutationImproved = mutationScoreDelta is >= MutationNoiseFloor;
        var metricImproved = coverageImproved || mutationImproved;
        var evidencePositive = validatedSuccess && metricImproved;

        return new EvaluationImpactDecision(
            validatedSuccess,
            coverageEvaluable,
            mutationEvaluable,
            impactEvaluable,
            coverageImproved,
            mutationImproved,
            metricImproved,
            evidencePositive,
            validatedSuccess && impactEvaluable && !metricImproved,
            evidencePositive ? true : impactEvaluable ? false : null);
    }
}

public sealed record EvaluationImpactDecision(
    bool ValidatedSuccess,
    bool CoverageEvaluable,
    bool MutationEvaluable,
    bool ImpactEvaluable,
    bool CoverageImproved,
    bool MutationImproved,
    bool MetricImproved,
    bool ValidatedEvidencePositive,
    bool ValidatedLowImpact,
    bool? PositiveImpact);
