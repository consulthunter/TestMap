using System.Text.Json;
using TestMap.Experiments.Selection;
using TestMap.Experiments.Tasks;
using TestMap.Generation;
using TestMap.Generation.Agents;
using TestMap.Generation.ModelCalls;
using TestMap.Models.AgentTools;
using TestMap.Models.Configuration.Experiment;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Services.Configuration;
using TestMap.UnitTests.Tasks;
using TestMap.UnitTests.TestGeneration.Patches;

namespace TestMap.UnitTests.AgentTools;

/// <summary>An agent as a generator. Nothing here has a database.</summary>
public sealed class AgentPatchWriterTests : IDisposable
{
    private static readonly PatchFeedback NotGoodEnough = new() { Passed = false, Reason = RepairReason.Failed };
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("testmap-agent-writer-");

    /// <summary>What to do comes from the task, and where from the candidate. The paths are the ones that the agent sees.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(false, "Task: add or extend tests for the target method. Keep changes focused.", "Do not remove existing tests.")]
    [InlineData(true, "Task: make the target test find more mistakes.", "Change nothing but that test.")]
    public async Task TheAgentIsTold_WhatToDoAndWhere(bool forATest, string instruction, string limits)
    {
        ITaskDefinition task = forATest ? new StrengthenTestTask() : new AddTestsTask();
        var candidate = TestCandidate.In(_folder.FullName, new CandidateMethod
        {
            MethodName = "Start",
            Signature = "void Start()",
            SubjectKind = forATest ? SubjectKind.Test : SubjectKind.Method,
            ExistingTestMethodName = "Existing"
        });
        if (forATest)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(candidate.TestFilePath)!);
            await File.WriteAllTextAsync(candidate.TestFilePath, "class ProgramTests { }");
        }

        await WriteAsync(new StandInAgent(), new RecordingTrial(NotGoodEnough), task, candidate);

        var prompt = await File.ReadAllTextAsync(Path.Combine(_folder.FullName, ".testmap", "prompt.md"));
        Assert.Equal(prompt, await File.ReadAllTextAsync(Path.Combine(_folder.FullName, "log", "prompt.md")));
        Assert.Contains(instruction, prompt);
        Assert.Contains(limits, prompt);
        Assert.Equal(forATest, prompt.Contains("Target test: Existing"));
        Assert.Contains("Target method: Start", prompt);
        Assert.Contains("Source file: /repository/src/Program.cs", prompt);
        Assert.Contains("Source project: /repository/src/App.csproj", prompt);
        Assert.Contains("Test project: /repository/tests/App.Tests.csproj", prompt);
        Assert.Contains($"Test file: /repository/tests/ProgramTests.cs{Environment.NewLine}", prompt);
        // Without a test of the method, the file can be a new one.
        Assert.Equal(!forATest, prompt.Contains(
            $"ProgramTests.cs{Environment.NewLine}The test file doesn't exist yet. Create it.{Environment.NewLine}"));
        Assert.Contains($"Constructors:{Environment.NewLine}Program (class):", prompt);
        Assert.DoesNotContain(_folder.FullName, prompt);

        var card = JsonSerializer.Deserialize<TaskCard>(
            await File.ReadAllTextAsync(Path.Combine(_folder.FullName, ".testmap", "task-card.json")),
            ConfigJsonSerializer.CreateOptions())!;
        Assert.Equal((task.Name, "Start", "void Start()", "Cover line 1."),
            (card.Task, card.TargetMemberName, card.TargetMemberSignature, card.TargetMemberWeakness));
        Assert.Equal(task.MayChange.Constraints, card.Constraints);
        Assert.Equal(["Existing"], card.MappedTests);
        Assert.Contains("Context evidence", await File.ReadAllTextAsync(Path.Combine(_folder.FullName, "log", "evidence-summary.md")));
    }

    /// <summary>An agent repairs by itself, so each attempt starts anew, until somebody has what they want.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task EachAttemptStartsAnew_UntilOneIsEnough()
    {
        var trial = new RecordingTrial(NotGoodEnough, NotGoodEnough with { Enough = true });

        await WriteAsync(new StandInAgent(), trial, attempts: 5);

        Assert.Equal(["start 1", "try 1", "start 2", "try 2"], trial.Events);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task ThePatch_IsWhatTheAgentChanged_WithoutItsOwnFiles()
    {
        var trial = new RecordingTrial(NotGoodEnough);

        await WriteAsync(
            new StandInAgent { ChangedFiles = ["tests/NewTests.cs", ".testmap/prompt.md"], Usage = new ModelUsage(900, 70) }, trial);

        var patch = Assert.IsType<AgentPatch>(Assert.Single(trial.Patches));
        Assert.Null(patch.Problem);
        Assert.Equal(ToolRunStatus.Completed, patch.Status);
        Assert.Equal(["tests/NewTests.cs"], patch.ChangedFiles);
        Assert.Equal((900, 70, TokenUsageVocabulary.ModelAnswers), (patch.Tokens.Input, patch.Tokens.Output, patch.Tokens.Source));
        Assert.Equal(TimeSpan.FromSeconds(5), patch.WritingTime);
        Assert.Equal("prompt", patch.Steps[0].Name);
    }

    /// <summary>What was used is on record, also when the changes couldn't be fetched afterwards.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task WhenTheChangesAreLost_TheRunIsStillOnRecord()
    {
        var trial = new RecordingTrial(NotGoodEnough);

        await WriteAsync(
            new StandInAgent { Usage = new ModelUsage(900, 70), CollectProblem = "Docker is gone" }, trial);

        var patch = Assert.IsType<AgentPatch>(Assert.Single(trial.Patches));
        Assert.Equal((ToolRunStatus.ToolCrashed, "Docker is gone"), (patch.Status, patch.RunProblem));
        Assert.Equal("tool", patch.Problem?.Stage);
        Assert.Equal((0, 900, "image"), (patch.ExitCode, patch.Tokens.Input, patch.ImageName));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task WithoutAKey_NothingStarts()
    {
        var trial = new RecordingTrial(NotGoodEnough);
        var tool = new ExperimentToolConfig
        {
            Id = "codex", RequiredEnvironmentVariables = ["TESTMAP_TEST_KEY_THAT_NOBODY_HAS"]
        };

        var problem = await Assert.ThrowsAsync<InvalidOperationException>(() => WriteAsync(new StandInAgent(), trial, tool: tool));

        Assert.Contains("TESTMAP_TEST_KEY_THAT_NOBODY_HAS", problem.Message);
        Assert.Empty(trial.Events);
    }

    /// <summary>It is told what is wrong with the test, and nothing about gaps, which aren't its task.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void ATestToChange_IsInThePrompt_WithItsProblem()
    {
        var task = new RemoveSmellTask();
        var candidate = TestCandidate.In(
            _folder.FullName,
            new CandidateMethod { SubjectKind = SubjectKind.Test, MethodName = "Start", ExistingTestMethodName = "Smelly" });
        var patch = new PatchTask(
            task.Name, candidate, candidate.Method, task.MayChange,
            new TestToChange("Smelly", "[Fact] public void Smelly() { }", "- The test smell 'empty-test'."));

        var card = AgentTaskCard.Create(patch, _folder.FullName, "/repository");

        Assert.Contains("Target test: Smelly", card.Prompt);
        Assert.Contains("What is wrong with the target test:\n- The test smell 'empty-test'.", card.Prompt.ReplaceLineEndings("\n"));
        Assert.Contains("The target test:\n[Fact] public void Smelly() { }", card.Prompt.ReplaceLineEndings("\n"));
        Assert.DoesNotContain("Coverage gap", card.Prompt);
        Assert.DoesNotContain("Mutation summary", card.Prompt);
        Assert.Equal("- The test smell 'empty-test'.", card.Card.TargetMemberWeakness);
        Assert.Equal("agent-tool-change-card-v1", AgentTaskCard.VersionFor(task.MayChange));
        Assert.Equal(AgentTaskCard.Version, AgentTaskCard.VersionFor(new AddTestsTask().MayChange));
    }

    public void Dispose()
    {
        _folder.Delete(true);
    }

    private async Task WriteAsync(
        IAgentToolRunner agent,
        RecordingTrial trial,
        ITaskDefinition? task = null,
        CandidateMethodContext? candidate = null,
        int attempts = 1,
        ExperimentToolConfig? tool = null)
    {
        task ??= new AddTestsTask();
        candidate ??= TestCandidate.In(_folder.FullName);
        var writer = new AgentPatchWriter(
            agent,
            new AgentToolEnvironmentResolver(),
            new AgentPatchOptions
            {
                Tool = tool ?? new ExperimentToolConfig { Id = "codex" },
                Providers = TestCandidate.Providers(),
                Generation = new GenerationConfig(),
                WorkspacePath = _folder.FullName,
                Attempts = attempts
            });
        trial.LogFolder = Path.Combine(_folder.FullName, "log");
        await writer.WriteAsync(new PatchTask(task.Name, candidate, candidate.Method, task.MayChange), trial);
    }

    private sealed class StandInAgent : IAgentToolRunner
    {
        public IReadOnlyList<string> ChangedFiles { get; init; } = ["tests/NewTests.cs"];
        public ModelUsage? Usage { get; init; }
        public string? CollectProblem { get; init; }

        public Task<string> FindWorkspaceFolderAsync(ExperimentToolConfig tool, CancellationToken cancellationToken)
        {
            return Task.FromResult("/repository");
        }

        public Task<ToolAvailabilityResult> CheckAvailabilityAsync(ExperimentToolConfig tool, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<ToolRunPreparationResult> PrepareAsync(ToolRunRequest request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new ToolRunPreparationResult { Success = true, ImageName = "image" });
        }

        public Task<ToolRunResult> RunAsync(ToolRunRequest request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new ToolRunResult { Elapsed = TimeSpan.FromSeconds(5), ModelAnswers = 2, Usage = Usage });
        }

        public Task<ToolRunCollectionResult> CollectAsync(ToolRunRequest request, CancellationToken cancellationToken)
        {
            return CollectProblem == null
                ? Task.FromResult(new ToolRunCollectionResult { ChangedFiles = ChangedFiles })
                : throw new InvalidOperationException(CollectProblem);
        }
    }
}
