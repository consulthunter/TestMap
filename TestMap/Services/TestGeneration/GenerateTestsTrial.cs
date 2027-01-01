using TestMap.App;
using TestMap.Models.Code;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Services.Measurement;
using TestMap.Services.Tasks;
using TestMap.Services.TestGeneration.Patches;
using TestMap.Services.TestGeneration.TargetSelection;
using TestMap.Services.TestGeneration.Workspace;

namespace TestMap.Services.TestGeneration;

/// <summary>Measures the patches that <c>generate-tests</c> gets, whoever wrote them, and keeps the first one that is good enough.</summary>
internal sealed class GenerateTestsTrial(
    ProjectContext context,
    IPatchMeasurementService measurement,
    IGenerationWorkspaceService workspace,
    ITaskDefinition task,
    CandidateMethodContext candidate,
    int? baselineTestRunId,
    TestAcceptanceConfig acceptance,
    bool showScores) : IPatchTrial<WrittenPatch>
{
    public bool Kept { get; private set; }
    public int Attempts { get; private set; }

    public Task<PatchPlace> StartAsync(PatchAttempt attempt, CancellationToken cancellationToken)
    {
        Attempts = attempt.Number;
        context.Project.Logger?.Information(
            "[Attempt {Attempt}] Generating a test for {MethodName}", attempt.Number, candidate.Method.MethodName);
        return Task.FromResult(new PatchPlace());
    }

    public async Task<PatchFeedback> TryAsync(WrittenPatch patch, CancellationToken cancellationToken)
    {
        context.Project.Logger?.Information(
            "It took {DurationSeconds:F2}s, {InputTokens} tokens in and {OutputTokens} out",
            patch.WritingTime.TotalSeconds,
            patch.Tokens.Input,
            patch.Tokens.Output);
        var measured = patch.Problem is { } problem
            ? PatchMeasurement.Of(problem)
            : await measurement.MeasureAsync(
                new PatchToMeasure
                {
                    Candidate = candidate,
                    Origin = MemberAnalysisOrigin.LlmAttempt(null),
                    BaselineTestRunId = baselineTestRunId
                },
                cancellationToken);
        var rejection = patch.Problem?.Summary ?? task.RejectionReason(measured.Evidence, acceptance);
        Kept = patch.Problem == null && rejection == null;
        if (Kept)
        {
            context.Project.Logger?.Information(
                "Generated test accepted. BaselineCoverage={BaselineCoverage:P}, NewCoverage={NewCoverage:P}, MutationScoreChange={MutationScoreChange}",
                candidate.Method.BaselineCoverage,
                measured.Metrics.CoverageAfter,
                measured.Metrics.MutationScoreDelta);
            await workspace.PersistAcceptedChangesAsync(
                $"Add generated test for {candidate.Method.MethodName}", cancellationToken);
        }
        else
        {
            context.Project.Logger?.Warning(
                "The test for {MethodName} isn't kept. Reason={Reason}, Compiled={Compiled}, Passed={Passed}, CoverageImproved={CoverageImproved}, Baseline={BaselineCoverage:P}, Current={NewCoverage:P}",
                candidate.Method.MethodName,
                rejection,
                measured.Compiled,
                measured.Passed,
                measured.Evidence.CoverageImproved,
                candidate.Method.BaselineCoverage,
                measured.Metrics.CoverageAfter);
            await workspace.RollbackChangesAsync(cancellationToken);
        }

        return measured.ToFeedback(showScores) with { Enough = Kept };
    }
}
