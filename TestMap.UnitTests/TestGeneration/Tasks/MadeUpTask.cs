using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef.Repositories.Experiment;
using TestMap.Services.TestGeneration.TargetSelection;
using TestMap.Services.TestGeneration.Tasks;

namespace TestMap.UnitTests.TestGeneration.Tasks;

/// <summary>
/// A second task that only tests know: write a test shorter without losing coverage. It works on a test, and success is the
/// opposite of adding tests, where unchanged coverage is a failure.
/// </summary>
internal static class MadeUpTask
{
    public const string Name = "ShortenTest";

    public static TaskCatalog Catalog { get; } = new([AddTestsTask.Definition, Create()]);

    public static TaskDefinition Create(TaskUse use = TaskUse.Experiments)
    {
        return new TaskDefinition
        {
            Name = Name,
            Target = TaskTargetKind.Test,
            Use = use,
            SelectionSettings = new HashSet<string>(),
            Approaches = new HashSet<TestGenerationApproach> { TestGenerationApproach.Naive },
            Executor = TestActionExecutorMode.BasicExtension,
            Instructions = ["Task: shorten the target test."],
            Constraints = ["Change only the target test."],
            Reached = x => x.CoverageDelta is { } change ? change >= 0 : null,
            RejectionReason = (_, _) => null
        };
    }
}

/// <summary>Chooses one test, and saves it as each task does.</summary>
internal sealed class MadeUpTargets(
    CandidateInventoryRepository inventory,
    MadeUpTargets.Target target) : ITaskTargets
{
    public sealed record Target(int TestMemberId, string TestName, Func<CandidateMethod, CandidateMethodContext> Describe);

    public string Task => MadeUpTask.Name;

    public async Task<List<CandidateMethod>> ChooseAsync(TargetChoice choice, CancellationToken cancellationToken = default)
    {
        return (await inventory.SaveSelectionAsync(choice.ExperimentRunId,
            [
                new CandidateInventoryItem
                {
                    Objective = Task, TargetKind = TaskTargetKind.Test, TargetName = target.TestName,
                    TargetTestMemberIds = [target.TestMemberId], SourceMethodName = "X"
                }
            ]))
            .Select(x => new CandidateMethod
            {
                CandidateInventoryId = x.Id, Objective = Task, TargetKind = TaskTargetKind.Test,
                TargetName = target.TestName, TargetTestMemberIds = [target.TestMemberId], MemberId = target.TestMemberId,
                MethodName = "X"
            })
            .ToList();
    }

    public Task<CandidateMethodContext?> DescribeAsync(
        CandidateMethod candidate, DateTime? baselineRecordedBefore = null, CancellationToken cancellationToken = default)
    {
        return System.Threading.Tasks.Task.FromResult<CandidateMethodContext?>(target.Describe(candidate));
    }
}
