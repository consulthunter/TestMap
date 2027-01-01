namespace TestMap.Models.Experiment;

/// <summary>Why a repair chain goes on. The next prompt asks for something else in each case.</summary>
public enum RepairReason
{
    /// <summary>No test came back, or it couldn't be put into the test file.</summary>
    NotApplied,

    /// <summary>It is in the test file, and the code didn't compile.</summary>
    NotBuilt,

    /// <summary>It was built, and the tests failed, were skipped or didn't run.</summary>
    Failed,

    /// <summary>Every test passed, and no measure got better.</summary>
    PassedWithoutGain
}

public static class RepairReasons
{
    /// <param name="failureStage">The stage that the attempt failed in, if it did.</param>
    public static RepairReason Of(
        bool passed, bool compiled, TestFailureKind failureKind, string? failureStage)
    {
        if (passed) return RepairReason.PassedWithoutGain;
        if (failureKind == TestFailureKind.Generation || failureStage == "application") return RepairReason.NotApplied;

        // An outage or an error of TestMap isn't a mistake in the code, so the prompt doesn't ask to fix compile errors.
        return !compiled && failureKind == TestFailureKind.Compilation ? RepairReason.NotBuilt : RepairReason.Failed;
    }
}
