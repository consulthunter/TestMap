using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Services.TestGeneration.Patches;

namespace TestMap.UnitTests.TestGeneration.Patches;

public sealed class RepairNotesTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public void AfterAPass_TheMeasuresOfThePromptsPathAreNamed()
    {
        var feedback = new PatchFeedback
        {
            Passed = true, Reason = RepairReason.PassedWithoutGain, Scores = new PatchScores(0.8, 0.8, 41.5, null, false)
        };

        var both = RepairNotes.Describe(feedback, MetricsDrivenPath.CoverageAndMutation);

        Assert.Contains("80 % before, 80 % with the test", both);
        Assert.Contains("Mutation score: could not be compared.", both);
        Assert.DoesNotContain("80", RepairNotes.Describe(feedback, null));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("Assert.Equal() Failure", "1 failure", "Assert.Equal() Failure")]
    [InlineData(" ", "The run ended early.", "The run ended early.")]
    [InlineData(null, null, "No message was recorded.")]
    public void AfterAFailure_ItsMessageIsGiven(string? errors, string? summary, string expected)
    {
        Assert.Equal(expected, RepairNotes.Describe(Failed(TestFailureKind.Runtime, errors, summary), null));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void EarlierAttempts_AreSummedUpWithoutTheLastOne()
    {
        var passed = new PatchFeedback { Passed = true, Reason = RepairReason.PassedWithoutGain };
        List<TriedPatch> tried =
        [
            new(Patch(1), passed),
            new(Patch(2), Failed(TestFailureKind.Runtime, "\nExpected 3\nat line 7")),
            new(Patch(3, "DuplicateTestMethod"), Failed(TestFailureKind.Generation, new string('x', 200))),
            new(Patch(4), passed)
        ];

        var summary = RepairNotes.SummarizeEarlier(tried);

        Assert.Equal(
            [
                "Earlier attempts, before the one above:",
                "  Attempt 1 (initial generation): passed, but tested nothing new",
                "  Attempt 2 (repair 1): runtime failure — Expected 3",
                $"  Attempt 3 (repair 2): application failure (DuplicateTestMethod) — {new string('x', 120)}…"
            ],
            summary.Split(Environment.NewLine));
        Assert.Empty(RepairNotes.SummarizeEarlier(tried.Take(1).ToList()));
    }

    private static ModelPatch Patch(int number, string outcome = "Success")
    {
        return new ModelPatch
        {
            Attempt = new PatchAttempt(number, number == 1 ? null : number - 1), TestCode = "x", ApplicationOutcome = outcome
        };
    }

    private static PatchFeedback Failed(TestFailureKind kind, string? errors, string? summary = null)
    {
        return new PatchFeedback
        {
            Passed = false, Reason = RepairReason.Failed, FailureKind = kind, Errors = errors, Summary = summary
        };
    }
}
