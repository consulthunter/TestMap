using System.Text.Json;
using TestMap.App;
using TestMap.Experiments.Selection;
using TestMap.Experiments.Tasks;
using TestMap.Generation;
using TestMap.Generation.Editing;
using TestMap.Generation.Execution;
using TestMap.Generation.Prompts;
using TestMap.Generation.Providers.Abstractions;
using TestMap.Generation.Strategies;
using TestMap.Generation.Validation;
using TestMap.Models;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.AiProviders;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;

namespace TestMap.UnitTests.TestGeneration.Patches;

/// <summary>
/// A model as a generator, with everything that a run uses but the model's server and the compiler. Nothing here has a database,
/// and nothing has ever chosen or measured a method.
/// </summary>
public sealed class ModelPatchWriterTests : IDisposable
{
    private static readonly PatchFeedback DoesNotBuild = new()
    {
        Passed = false, Reason = RepairReason.NotBuilt, FailureKind = TestFailureKind.Compilation, Errors = "CS0103: no Foo here"
    };

    private static readonly PatchFeedback Passes = new() { Passed = true, Reason = RepairReason.PassedWithoutGain };
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("testmap-model-writer-");

    [Fact]
    [Trait("Category", "Unit")]
    public async Task ATask_BecomesATestInItsFile_WithWhatItUsedAndALog()
    {
        var inTheFile = string.Empty;
        var trial = new RecordingTrial(Passes) { Look = _ => inTheFile = File.ReadAllText(TestFile) };

        await WriteAsync(trial, GenerationBudgetMode.PassAt1, [Answer("First")]);

        var patch = Assert.IsType<ModelPatch>(Assert.Single(trial.Patches));
        Assert.Null(patch.Problem);
        Assert.Contains("public void First()", inTheFile);
        Assert.Equal(inTheFile, patch.FileContents);
        Assert.Equal(("First", "Success"), (patch.TestMethodName, patch.ApplicationOutcome));
        Assert.Contains("Cover line 1.", Assert.Single(patch.Answer!.Steps).Prompt);
        Assert.Equal(TokenUsageVocabulary.CompleteEstimated, patch.Tokens.Status);
        Assert.True(patch.Tokens.Input > 0);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(GenerationBudgetMode.PassAt1, 1, null)]
    [InlineData(GenerationBudgetMode.PassAt5, 5, null)]
    [InlineData(GenerationBudgetMode.PassAt1RepairAt5, 5, 4)]
    public async Task TheBudget_SaysHowManyPatches_AndWhatTheyRepair(GenerationBudgetMode budget, int count, int? lastRepairs)
    {
        var trial = new RecordingTrial(DoesNotBuild) { Look = _ => WriteTestFile() };

        await WriteAsync(trial, budget, Enumerable.Range(1, count).Select(x => Answer($"Test{x}")));

        Assert.Equal(count, trial.Patches.Count);
        Assert.Equal(new PatchAttempt(count, lastRepairs), trial.Patches[^1].Attempt);
        Assert.Equal(
            lastRepairs == null ? $"start {count}" : $"start {count}, repairs {lastRepairs}", trial.Events[^2]);
    }

    /// <summary>The next prompt holds the last test and what was heard about it, and the chain ends with the first pass.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task ARepair_IsToldWhatTheBuildSaid_AndStopsAtAPass()
    {
        var trial = new RecordingTrial(DoesNotBuild, DoesNotBuild with { Errors = "CS1002" }, Passes) { Look = _ => WriteTestFile() };

        var prompts = await WriteAsync(
            trial, GenerationBudgetMode.PassAt1RepairAt5, [Answer("One"), Answer("Two"), Answer("Three"), Answer("Four")]);

        Assert.Equal(3, trial.Patches.Count);
        Assert.Contains("CS0103: no Foo here", prompts[1]);
        Assert.Contains("public void One()", prompts[1]);
        Assert.DoesNotContain("Earlier attempts", prompts[1]);
        Assert.Contains("Attempt 1 (initial generation): build failure — CS0103: no Foo here", prompts[2]);
        Assert.Contains("CS1002", prompts[2]);
    }

    /// <summary>Scores reach a prompt only when whoever measures gives them away.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task WithScores_TheChainGoesOnAfterAPassWithoutAGain()
    {
        var unimproved = Passes with { Scores = new PatchScores(0.5, 0.5, 40, 40, false) };
        var trial = new RecordingTrial(unimproved, unimproved with { Scores = new PatchScores(0.5, 0.75, 40, 40, true) })
        {
            Look = _ => WriteTestFile()
        };

        var prompts = await WriteAsync(trial, GenerationBudgetMode.PassAt1RepairAt5, [Answer("One"), Answer("Two"), Answer("Three")]);

        Assert.Equal(2, trial.Patches.Count);
        Assert.Contains("50 % before, 50 % with the test", prompts[1]);
    }

    /// <summary>A test that is there gets prompts of its own: what is wrong with it, and no gap to close.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task ATestToChange_IsShownWithItsProblem_AndReplaced()
    {
        const string smelly = "[Fact]\n    public void Smelly() { if (true) return; }";
        void Write() => File.WriteAllText(TestFile, $"namespace App.Tests;\npublic class ProgramTests\n{{\n    {smelly}\n}}\n");
        Directory.CreateDirectory(Path.GetDirectoryName(TestFile)!);
        Write();
        var unmet = Passes with { Scores = new PatchScores(0.5, 0.5, 40, 40, false, ["mutants-kept: no (2 before, 1 after)"]) };
        var inTheFile = new List<string>();
        var trial = new RecordingTrial(DoesNotBuild, unmet, Passes with { Scores = new PatchScores(0.5, 0.5, 40, 40, true, []) })
        {
            Look = _ =>
            {
                inTheFile.Add(File.ReadAllText(TestFile));
                Write();
            }
        };

        var prompts = await WriteAsync(
            trial, GenerationBudgetMode.PassAt1RepairAt5, [Answer("Smelly"), Answer("Other"), Answer("Smelly"), Answer("Smelly")],
            toChange: new TestToChange("Smelly", smelly, "- The test smell 'conditional-test': an if."));

        Assert.Equal(3, trial.Patches.Count);
        Assert.Equal(["Success", "RenamedTest", "Success"], trial.Patches.Cast<ModelPatch>().Select(x => x.ApplicationOutcome));
        Assert.Equal("namespace App.Tests;\npublic class ProgramTests\n{\n    [Fact]\n    public void Smelly() { }\n}\n", inTheFile[0]);
        Assert.All(prompts, x =>
        {
            Assert.Contains("The test smell 'conditional-test'", x);
            Assert.Contains("Do not change production code", x);
            Assert.Contains(smelly, x);
            Assert.DoesNotContain("Cover line 1.", x);
        });
        Assert.Contains("CS0103: no Foo here", prompts[1]);
        Assert.Contains("- mutants-kept: no (2 before, 1 after)", prompts[2]);
        Assert.Equal("test-change-v1", Assert.Single(((ModelPatch)trial.Patches[0]).Answer!.Steps).PromptVersion);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task WhenOneIsEnough_NoOtherIsAskedFor()
    {
        var trial = new RecordingTrial(Passes with { Enough = true });

        var prompts = await WriteAsync(trial, GenerationBudgetMode.PassAt5, [Answer("One"), Answer("Two")]);

        Assert.Single(prompts);
    }

    /// <summary>Each of the five counts, so a chain that never got a test has five attempts on record.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task WithoutAnAnswer_ThereIsNothingToRepair()
    {
        var noAnswer = new PatchFeedback
        {
            Passed = false, Reason = RepairReason.NotApplied, FailureKind = TestFailureKind.Generation
        };
        var trial = new RecordingTrial(noAnswer);

        var prompts = await WriteAsync(trial, GenerationBudgetMode.PassAt1RepairAt5, ["__throw__"]);

        Assert.Single(prompts);
        Assert.Equal(5, trial.Patches.Count);
        Assert.All(trial.Patches, x => Assert.Equal((TestFailureKind.Generation, "generation"), (x.Problem!.Kind, x.Problem.Stage)));
        Assert.Contains("the server is gone", trial.Patches[0].Problem!.Summary);
        Assert.Equal("No previous attempt available for repair.", trial.Patches[1].Problem!.Summary);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task AnAnswerThatDoesNotFitIntoTheFile_IsAProblem_AndLeavesTheFileAlone()
    {
        var trial = new RecordingTrial(DoesNotBuild);

        await WriteAsync(trial, GenerationBudgetMode.PassAt1, [Answer("Existing")]);

        var patch = Assert.IsType<ModelPatch>(Assert.Single(trial.Patches));
        Assert.Equal(("application", "DuplicateTestMethod"), (patch.Problem?.Stage, patch.ApplicationOutcome));
        Assert.Null(patch.FileContents);
        Assert.Equal(EmptyTestFile, await File.ReadAllTextAsync(TestFile));
    }

    /// <summary>What the compiler is sure about isn't worth a build. It is told like an error of the build.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task WhatTheCompilerTurnsDown_IsAProblemToo()
    {
        var error = new RoslynDiagnosticSnapshot
        {
            Id = "CS1002", Severity = "Error", Message = "; expected", FilePath = TestFile, StartLine = 6, StartColumn = 4
        };
        var trial = new RecordingTrial(DoesNotBuild);

        await WriteAsync(trial, GenerationBudgetMode.PassAt1, [Answer("New")], new Compiler(error));

        var patch = Assert.IsType<ModelPatch>(Assert.Single(trial.Patches));
        Assert.Equal((TestFailureKind.Compilation, "roslyn-pre-build"), (patch.Problem?.Kind, patch.Problem?.Stage));
        Assert.Equal($"CS1002 Error {TestFile}(7,5): ; expected", patch.Problem?.Errors);
        Assert.Contains("public void New()", patch.FileContents);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("Success", true)]
    [InlineData(null, true)]
    [InlineData("MalformedTestMethod", false)]
    public async Task TheFileIsKeptAsItIs_WhenThePatchIsInIt(string? outcome, bool kept)
    {
        const string contents = "public class WidgetTests\r\n{\r\n    // exact snapshot\r\n}\r\n";
        await File.WriteAllTextAsync(TestFile, contents);

        var patch = await ModelPatchWriter.ReadFileAsync(
            new ModelPatch { Attempt = new PatchAttempt(1), ApplicationOutcome = outcome }, TestFile);

        Assert.Equal(kept ? (TestFile, contents) : (null, null), (patch.FilePath, patch.FileContents));
    }

    public void Dispose()
    {
        _folder.Delete(true);
    }

    private const string EmptyTestFile = """
                                         namespace App.Tests;

                                         public class ProgramTests
                                         {
                                             [Fact]
                                             public void Existing() { }
                                         }
                                         """;

    private string TestFile => Path.Combine(_folder.FullName, "tests", "ProgramTests.cs");

    public ModelPatchWriterTests()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(TestFile)!);
        WriteTestFile();
    }

    private void WriteTestFile()
    {
        File.WriteAllText(TestFile, EmptyTestFile);
    }

    private static string Answer(string name)
    {
        return JsonSerializer.Serialize(new
        {
            requiredUsings = Array.Empty<string>(),
            helperMethods = Array.Empty<string>(),
            testMethodName = name,
            testMethod = $"[Fact]\npublic void {name}() {{ }}"
        });
    }

    /// <returns>What the model was asked.</returns>
    private async Task<List<string>> WriteAsync(
        IPatchTrial<ModelPatch> trial, GenerationBudgetMode budget, IEnumerable<string> answers, Compiler? compiler = null,
        TestToChange? toChange = null)
    {
        var config = new TestMapConfig { AiProviderConfig = TestCandidate.Providers() };
        var context = new ProjectContext(new ProjectModel(config: config));
        var server = new Server(answers);
        var editor = new TestCodeEditService();
        var writers = new ModelPatchWriterFactory(
            context,
            new TestGenerationPipelineService(context, config, [server]),
            [new MetricsDrivenGenerationApproach(), new NaiveGenerationApproach()],
            new GeneratedTestApplicationService(
                [new BasicExtensionTestActionExecutor(editor, new BasicExtensionPatchApplicationService()), new ReplaceTestActionExecutor()]),
            compiler ?? new Compiler());
        var candidate = TestCandidate.In(_folder.FullName);

        await writers.Create(new ModelPatchOptions
        {
            Provider = AiProvider.OpenAi,
            Approach = toChange == null ? TestGenerationApproach.MetricsDriven : TestGenerationApproach.Naive,
            MetricsPath = toChange == null ? MetricsDrivenPath.CoverageAndMutation : null,
            Budget = budget,
            Steps = new GenerationStepConfig { EnableSpeculativePlanning = false }
        }).WriteAsync(
            new PatchTask(
                TaskNames.AddTests, candidate, candidate.Method,
                toChange == null ? new AddTestsTask().MayChange : new RemoveSmellTask().MayChange, toChange),
            trial);
        return server.Prompts;
    }

    private sealed class Server(IEnumerable<string> answers) : IAiGenerationProvider
    {
        private readonly Queue<string> _answers = new(answers);
        public List<string> Prompts { get; } = [];
        public AiProvider Provider => AiProvider.OpenAi;

        public Task CreateAsync(IAiProviderConfig providerConfig, AiProviderMode mode, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public IReadOnlyList<string> GetTokenizableInputSegments(string prompt)
        {
            return [prompt];
        }

        public Task<string> GenerateAsync(string prompt, double temperature = 0, CancellationToken cancellationToken = default)
        {
            Prompts.Add(prompt);
            var answer = _answers.Dequeue();
            return answer == "__throw__" ? throw new HttpRequestException("the server is gone") : Task.FromResult(answer);
        }
    }

    private sealed class Compiler(params RoslynDiagnosticSnapshot[] errors) : IRoslynGeneratedTestValidationService
    {
        public Task<RoslynGeneratedTestDiagnosticSnapshot> CaptureBeforeAsync(
            CandidateMethodContext context, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new RoslynGeneratedTestDiagnosticSnapshot { Captured = true });
        }

        public Task<RoslynGeneratedTestValidationResult> ValidateAfterApplicationAsync(
            CandidateMethodContext context,
            RoslynGeneratedTestDiagnosticSnapshot before,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new RoslynGeneratedTestValidationResult
            {
                Succeeded = errors.Length == 0, Before = before, NewDiagnostics = errors
            });
        }
    }
}
