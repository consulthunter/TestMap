using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Services.Experiment.Execution;
using ExperimentTestExecution = TestMap.Models.Experiment.TestExecution;

namespace TestMap.UnitTests.Experiment.Execution;

public sealed class RepairReasonTests
{
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(false, false, TestFailureKind.Generation, "application", RepairReason.NotApplied)]
    [InlineData(false, false, TestFailureKind.Compilation, "roslyn-pre-build", RepairReason.NotBuilt)]
    [InlineData(false, false, TestFailureKind.Compilation, "build", RepairReason.NotBuilt)]
    [InlineData(false, true, TestFailureKind.Runtime, "test", RepairReason.Failed)]
    [InlineData(false, false, TestFailureKind.Infrastructure, "execution", RepairReason.Failed)]
    [InlineData(true, true, TestFailureKind.None, null, RepairReason.PassedWithoutGain)]
    public void Of_TellsTheFourReasonsApart(
        bool passed, bool compiled, TestFailureKind kind, string? stage, RepairReason expected)
    {
        Assert.Equal(expected, RepairReasons.Of(passed, compiled, kind, stage));
    }
}
