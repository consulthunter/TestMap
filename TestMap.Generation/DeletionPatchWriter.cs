using System.Diagnostics;
using TestMap.Generation.Editing;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;

namespace TestMap.Generation;

/// <summary>
/// Takes out the tests of a group that the others make redundant, and asks nobody. It is what a model that merges them is
/// compared with. There is one attempt, because a second one would be the same.
/// </summary>
public sealed class DeletionPatchWriter : IPatchWriter<ModelPatch>
{
    public async Task WriteAsync(PatchTask task, IPatchTrial<ModelPatch> trial, CancellationToken cancellationToken = default)
    {
        var group = task.ToChange?.Group ??
                    throw new InvalidOperationException(
                        $"The task '{task.Name}' has no group of tests, so {nameof(TestGenerationApproach.Deletion)} can't be used for it.");
        var attempt = new PatchAttempt(1);
        await trial.StartAsync(attempt, cancellationToken);

        var applying = Stopwatch.StartNew();
        var removed = TestGroupReplacement.Remove(task.Candidate, group);
        var patch = await ModelPatchWriter.ReadFileAsync(
            new ModelPatch
            {
                Attempt = attempt,
                Tokens = new TokenUse(null, null, TokenUsageVocabulary.NotApplicable, null, TokenUsageVocabulary.Policy),
                ApplicationOutcome = removed.Outcome,
                Problem = removed.Problem == null
                    ? null
                    : new PatchProblem(
                        TestFailureKind.Generation, "application", "generated_test_application_failed", removed.Problem, removed.Problem)
            },
            task.Candidate.TestFilePath, cancellationToken);
        await trial.TryAsync(patch with { ApplyingTime = applying.Elapsed }, cancellationToken);
    }
}
