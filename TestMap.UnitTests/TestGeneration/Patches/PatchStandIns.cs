using TestMap.Experiments.Execution;
using TestMap.Experiments.Measurement;
using TestMap.Experiments.Selection;
using TestMap.Generation;
using TestMap.Models.Configuration.AiProviders;
using TestMap.Models.Experiment;
using TestMap.Models.Targets;
using TestMap.Services.TestExecution.Machine;

namespace TestMap.UnitTests.TestGeneration.Patches;

internal static class TestCandidate
{
    /// <summary>A server with a key, so that a model and an agent can start.</summary>
    public static AiProviderConfig Providers()
    {
        var providers = new AiProviderConfig();
        providers.OpenAi.ApiKey = "test";
        return providers;
    }

    /// <summary>A method with a test class in a folder. The class isn't written.</summary>
    public static CandidateMethodContext In(string folder, CandidateMethod? method = null, int? line = null)
    {
        method ??= new CandidateMethod { MethodName = "Start", Signature = "void Start(TextReader reader)" };
        var source = Path.Combine(folder, "src", "Program.cs");
        return new CandidateMethodContext
        {
            Method = method,
            MethodSignature = method.Signature,
            ContainingClass = "public class Program {}",
            TestNamespace = "App.Tests",
            TestClassName = "ProgramTests",
            TestFilePath = Path.Combine(folder, "tests", "ProgramTests.cs"),
            SourceFilePath = source,
            SourceLocation = new CandidateSourceLocation { SourceFilePath = source, StartLine = 1, EndLine = 10 },
            TestLocation = line == null ? null : new CandidateTestLocation { StartLine = line },
            SourceProjectPath = Path.Combine(folder, "src", "App.csproj"),
            TestProjectPath = Path.Combine(folder, "tests", "App.Tests.csproj"),
            TargetBuildFramework = "net10.0",
            SolutionFilePath = Path.Combine(folder, "App.sln"),
            ExampleTest = "[Fact] public void Existing() {}",
            TestClass = "public class ProgramTests {}",
            TestFileContents = "namespace App.Tests; public class ProgramTests { }",
            TestSupportContext = "No helpers.",
            TestFramework = "xUnit",
            TestDependencies = string.Empty,
            ConstructorSignatures = $"Program (class):{Environment.NewLine}- public Program(TextReader reader)",
            CoverageGapSummary = "Cover line 1."
        };
    }
}

/// <summary>Writes down what a generator does, and answers each patch with the next of its answers.</summary>
internal sealed class RecordingTrial(params PatchFeedback[] answers) : IPatchTrial<WrittenPatch>
{
    public List<string> Events { get; } = [];
    public List<WrittenPatch> Patches { get; } = [];

    /// <summary>Called with each patch while it is in the checkout.</summary>
    public Action<WrittenPatch>? Look { get; init; }

    public string LogFolder { get; set; } = string.Empty;

    public Task<PatchPlace> StartAsync(PatchAttempt attempt, CancellationToken cancellationToken)
    {
        Events.Add(attempt.RepairOf is { } repaired ? $"start {attempt.Number}, repairs {repaired}" : $"start {attempt.Number}");
        return Task.FromResult(new PatchPlace($"{attempt.Number}", LogFolder));
    }

    public Task<PatchFeedback> TryAsync(WrittenPatch patch, CancellationToken cancellationToken)
    {
        Events.Add($"try {patch.Attempt.Number}");
        Patches.Add(patch);
        Look?.Invoke(patch);
        return Task.FromResult(answers[Math.Min(Patches.Count, answers.Length) - 1]);
    }
}

/// <summary>A checkout that nobody changes.</summary>
internal sealed class UnwatchedCheckout : ICheckoutWatch
{
    public WorkspaceIntegrityStatus Status { get; init; } = WorkspaceIntegrityStatus.VerifiedExpectedChanges;
    public List<string> Events { get; } = [];

    public Task<WorkspaceIntegrityObservation> RequireAsync(
        IntegrityCheckpoint checkpoint, int? attemptNumber, CancellationToken cancellationToken)
    {
        return Task.FromResult(Found(checkpoint, WorkspaceIntegrityStatus.VerifiedClean));
    }

    public Task StartAttemptAsync(int attemptNumber, CancellationToken cancellationToken)
    {
        Events.Add($"start {attemptNumber}");
        return Task.CompletedTask;
    }

    public Task<WorkspaceIntegrityObservation> LookAfterAttemptAsync(int attemptNumber, CancellationToken cancellationToken)
    {
        return Task.FromResult(Found(IntegrityCheckpoint.PostAttemptPreAnalysis, Status));
    }

    public Task RestoreAsync(int? attemptNumber, CancellationToken cancellationToken)
    {
        Events.Add($"restore {attemptNumber}");
        return Task.CompletedTask;
    }

    public WorkStopwatch StartStopwatch()
    {
        return new WorkStopwatch(() => TimeSpan.Zero);
    }

    private static WorkspaceIntegrityObservation Found(IntegrityCheckpoint checkpoint, WorkspaceIntegrityStatus status)
    {
        return new WorkspaceIntegrityObservation(
            1, 1, "target", null, null, null, checkpoint, "a", "a", true, false, status, "the details", DateTimeOffset.UtcNow);
    }
}

/// <summary>Says of every patch that its tests pass and cover more than before.</summary>
internal sealed class PassingMeasurement : IPatchMeasurementService
{
    public List<PatchToMeasure> Measured { get; } = [];

    public Task<PatchMeasurement> MeasureAsync(PatchToMeasure patch, CancellationToken cancellationToken = default)
    {
        Measured.Add(patch);
        return Task.FromResult(new PatchMeasurement
        {
            Compiled = true,
            TestsRan = true,
            Passed = true,
            Metrics = new AttemptMetricComparison(0.5, 0.75, 0.25, "Paired", 40, 40, 0, "Paired", "Measured")
        });
    }
}
