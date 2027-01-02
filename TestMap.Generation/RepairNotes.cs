using System.Text;
using TestMap.Generation.Prompts;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;

namespace TestMap.Generation;

/// <summary>An attempt of a repair chain, and what was heard about it.</summary>
public sealed record TriedPatch(ModelPatch Patch, PatchFeedback Feedback);

/// <summary>What the next prompt of a repair chain is told about the attempts before it.</summary>
internal static class RepairNotes
{
    /// <summary>What happened to the last attempt: the errors, or after a passing test the measures that didn't improve.</summary>
    public static string Describe(PatchFeedback feedback, MetricsDrivenPath? path)
    {
        if (feedback is { Reason: RepairReason.PassedWithoutGain, Scores.Unmet: { } unmet })
            return unmet.Count == 0
                ? "The tests pass."
                : string.Join(Environment.NewLine, unmet.Select(x => $"- {x}"));
        if (feedback.Reason == RepairReason.PassedWithoutGain)
            return RepairInstructions.Unimproved(
                path,
                feedback.Scores?.CoverageBefore,
                feedback.Scores?.CoverageAfter,
                feedback.Scores?.MutationScoreBefore,
                feedback.Scores?.MutationScoreAfter);

        return new[] { feedback.Errors, feedback.Summary }
            .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "No message was recorded.";
    }

    /// <summary>
    /// One line for each attempt before the last one, so that the model doesn't try the same again. The last one is in the
    /// prompt with all there is to say, so this is empty for the first repair.
    /// </summary>
    public static string SummarizeEarlier(IReadOnlyList<TriedPatch> tried)
    {
        if (tried.Count < 2) return string.Empty;

        var text = new StringBuilder("Earlier attempts, before the one above:");
        foreach (var (patch, feedback) in tried.SkipLast(1))
        {
            var number = patch.Attempt.Number;
            var label = patch.Attempt.RepairOf != null ? $"repair {number - 1}" : "initial generation";
            var error = FirstLine(feedback.Errors);
            text.AppendLine();
            text.Append($"  Attempt {number} ({label}): {Outcome(patch, feedback)}{(error.Length > 0 ? $" — {error}" : "")}");
        }

        return text.ToString();
    }

    private static string Outcome(ModelPatch patch, PatchFeedback feedback)
    {
        if (feedback.Passed)
            return feedback.Scores?.Unmet is { Count: > 0 } unmet
                ? $"passed, but {string.Join("; ", unmet)}"
                : "passed, but tested nothing new";
        if (!string.IsNullOrWhiteSpace(patch.ApplicationOutcome) &&
            !patch.ApplicationOutcome.Equals("Success", StringComparison.OrdinalIgnoreCase))
            return $"application failure ({patch.ApplicationOutcome})";

        return feedback.FailureKind switch
        {
            TestFailureKind.Compilation => "build failure",
            TestFailureKind.Runtime => "runtime failure",
            TestFailureKind.Assertion => "assertion failure",
            TestFailureKind.Generation => "generation failure",
            _ => "failure"
        };
    }

    private static string FirstLine(string? errors)
    {
        var line = (errors ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? string.Empty;
        return line.Length > 120 ? line[..120] + "…" : line;
    }
}
