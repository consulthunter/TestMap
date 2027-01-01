using System.Globalization;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;

namespace TestMap.Services.TestGeneration;

/// <summary>What a repair prompt says about the attempt before it, and what it asks for, for each <see cref="RepairReason"/>.</summary>
internal sealed record RepairInstructions(string WhatHappened, string Objective, string EvidenceTitle, string BehaviorRule)
{
    private const string KeepBehavior =
        "Do not change the test's intended behavior or rename the test method unless the name itself caused the failure.";

    public static RepairInstructions For(RepairReason reason)
    {
        return reason switch
        {
            RepairReason.NotApplied => new(
                "The previous answer could not be added to the test file, so nothing was built or run.",
                "Return a corrected answer that can be added to the test file.",
                "Why it could not be added",
                KeepBehavior),
            RepairReason.NotBuilt => new(
                "The previous test was added to the test file, and the code did not compile.",
                "Fix only the compilation and integration errors shown below. Preserve the intended test behavior.",
                "Build errors",
                KeepBehavior),
            RepairReason.Failed => new(
                "The test run with the previous test did not pass.",
                "Correct the test so that it runs and passes: its setup, its inputs or what it expects. " +
                "Do not weaken or remove an assertion only to make it pass.",
                "Test run output",
                KeepBehavior),
            RepairReason.PassedWithoutGain => new(
                "The previous test compiled and passed, but it checked nothing that the existing tests do not check already.",
                "Return a stronger test: reach behavior of the target method that is not tested yet, or check its results more " +
                "precisely. There is no error to fix.",
                "What did not improve",
                "You may choose another scenario, other inputs, other assertions and another test name. " +
                "The test must still compile and pass."),
            _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, null)
        };
    }

    /// <summary>
    /// Says which measures the passing test left as they were. Only the ones that this way of prompting shows at all:
    /// without a path, a prompt has no coverage and no mutants.
    /// </summary>
    public static string Unimproved(
        MetricsDrivenPath? path, double? coverageBefore, double? coverageAfter, double? scoreBefore, double? scoreAfter)
    {
        List<string> lines = [];
        if (path is MetricsDrivenPath.Coverage or MetricsDrivenPath.CoverageAndMutation)
            lines.Add(Line("Line coverage of the target method", coverageBefore * 100, coverageAfter * 100));
        if (path is MetricsDrivenPath.Mutation or MetricsDrivenPath.CoverageAndMutation)
            lines.Add(Line("Mutation score", scoreBefore, scoreAfter));

        return lines.Count == 0
            ? "No new behavior of the target method was tested."
            : string.Join(Environment.NewLine, lines);
    }

    private static string Line(string measure, double? before, double? after)
    {
        return before == null || after == null
            ? $"- {measure}: could not be compared."
            : string.Create(CultureInfo.InvariantCulture, $"- {measure}: {before:0.#} % before, {after:0.#} % with the test.");
    }
}
