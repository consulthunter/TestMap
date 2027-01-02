using System.Diagnostics;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TestMap.App;
using TestMap.Generation.Execution;
using TestMap.Generation.Prompts;
using TestMap.Generation.Strategies;
using TestMap.Generation.Validation;
using TestMap.Models.Experiment;

namespace TestMap.Generation;

/// <summary>Starts a <see cref="ModelPatchWriter"/> for one model and one way to ask it.</summary>
public sealed class ModelPatchWriterFactory(
    ProjectContext context,
    ITestGenerationPipelineService pipeline,
    IEnumerable<ITestGenerationApproach> approaches,
    IGeneratedTestApplicationService application,
    IRoslynGeneratedTestValidationService compiler)
{
    private readonly Dictionary<Models.Configuration.Testing.Generation.TestGenerationApproach, ITestGenerationApproach>
        _approaches = approaches.ToDictionary(x => x.Strategy);

    public IPatchWriter<ModelPatch> Create(ModelPatchOptions options)
    {
        if (options.Approach == Models.Configuration.Testing.Generation.TestGenerationApproach.Deletion)
            return new DeletionPatchWriter();
        return new ModelPatchWriter(context, pipeline, GetApproach(options.Approach), application, compiler, options);
    }

    public ITestGenerationApproach GetApproach(Models.Configuration.Testing.Generation.TestGenerationApproach approach)
    {
        return _approaches.GetValueOrDefault(approach) ??
               throw new InvalidOperationException($"No generation approach is registered for '{approach}'.");
    }
}

/// <summary>
/// Has a model write tests. It asks the model, puts its answer into the test file, and lets the compiler read it before anyone
/// builds it. In a repair chain it tells the model what became of the last test.
/// </summary>
public sealed class ModelPatchWriter(
    ProjectContext context,
    ITestGenerationPipelineService pipeline,
    ITestGenerationApproach approach,
    IGeneratedTestApplicationService application,
    IRoslynGeneratedTestValidationService compiler,
    ModelPatchOptions options) : IPatchWriter<ModelPatch>
{
    public async Task WriteAsync(PatchTask task, IPatchTrial<ModelPatch> trial, CancellationToken cancellationToken = default)
    {
        List<TriedPatch> tried = [];
        foreach (var planned in GenerationBudgetPlanner.Plan(options.Budget))
        {
            var attempt = new PatchAttempt(
                planned.AttemptNumber, planned.IsRepair ? tried[^1].Patch.Attempt.Number : null);
            await trial.StartAsync(attempt, cancellationToken);
            var patch = await WriteAsync(task, attempt, tried, cancellationToken);
            var feedback = await trial.TryAsync(patch, cancellationToken);
            tried.Add(new TriedPatch(patch, feedback));
            if (feedback.Enough) return;

            var repairs = options.Budget == Models.Configuration.Testing.Generation.GenerationBudgetMode.PassAt1RepairAt5;
            if (repairs && RepairRules.IsFinished(
                    feedback.Passed, feedback.Scores?.Improved == true, feedback.Scores != null)) return;
        }
    }

    private async Task<ModelPatch> WriteAsync(
        PatchTask task, PatchAttempt attempt, IReadOnlyList<TriedPatch> tried, CancellationToken cancellationToken)
    {
        var repaired = attempt.RepairOf != null ? tried[^1] : null;
        if (repaired is { Patch.TestCode: null })
            return new ModelPatch { Attempt = attempt, Problem = NoAnswer("No previous attempt available for repair.") };

        var writing = Stopwatch.StartNew();
        var answer = repaired == null
            ? await pipeline.GenerateTestAsync(CreateRequest(task), cancellationToken)
            : await pipeline.RepairTestAsync(CreateRepairRequest(task, attempt, tried), cancellationToken);
        writing.Stop();

        var patch = new ModelPatch
        {
            Attempt = attempt,
            Answer = answer,
            WritingTime = writing.Elapsed,
            Tokens = new TokenUse(
                answer.InputTokens, answer.OutputTokens, answer.UsageStatus, answer.UsageSource, answer.UsagePolicyVersion)
        };
        if (!answer.Success || string.IsNullOrEmpty(answer.GeneratedTest))
            return patch with
            {
                Problem = NoAnswer(answer.ErrorMessage ??
                                   (repaired == null ? "Generation failed" : $"Repair {attempt.Number} failed"))
            };

        var applying = Stopwatch.StartNew();
        patch = await ApplyAsync(
            task,
            patch with
            {
                TestCode = answer.GeneratedTest,
                TestMethodName = answer.TestMethodName ??
                                 (repaired == null ? null : task.Candidate.Method.MethodName)
            },
            cancellationToken);
        patch = await ReadFileAsync(patch, task.Candidate.TestFilePath, cancellationToken);
        return patch with { ApplyingTime = applying.Elapsed };
    }

    private async Task<ModelPatch> ApplyAsync(PatchTask task, ModelPatch patch, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(patch.TestCode) || string.IsNullOrWhiteSpace(patch.TestMethodName))
            return patch with
            {
                Problem = new PatchProblem(
                    TestFailureKind.Generation, "generation", "generated_test_missing",
                    "Generated test code or method name was missing.")
            };

        try
        {
            return await ApplyAndCheckAsync(task, patch, patch.TestCode, patch.TestMethodName, cancellationToken);
        }
        catch (Exception problem) when (problem is not OperationCanceledException)
        {
            context.Project.Logger?.Error(problem, "The generated test could not be applied.");
            return patch with
            {
                Problem = new PatchProblem(
                    TestFailureKind.Infrastructure, "execution", "unexpected_execution_exception",
                    "An unexpected exception occurred while executing the generated test.", problem.ToString())
            };
        }
    }

    private async Task<ModelPatch> ApplyAndCheckAsync(
        PatchTask task, ModelPatch patch, string testCode, string testMethodName, CancellationToken cancellationToken)
    {
        const string skipped = "Roslyn validation is disabled by generation step configuration.";
        var before = options.ChecksBeforeBuild
            ? await compiler.CaptureBeforeAsync(task.Candidate, cancellationToken)
            : RoslynGeneratedTestDiagnosticSnapshot.Skip(skipped);

        var applied = await application.ApplyAsync(
            task.Candidate, testCode, testMethodName, task.MayChange.Executor, task.ToChange, cancellationToken);
        patch = patch with
        {
            ApplicationOutcome = applied.PatchApplicationOutcome,
            AddedUsings = applied.AppliedUsingCount,
            AddedHelpers = applied.AppliedHelperCount
        };
        if (!applied.Success)
            return patch with
            {
                Problem = new PatchProblem(
                    TestFailureKind.Generation, "application", "generated_test_application_failed",
                    applied.ErrorMessage, applied.ErrorMessage)
            };

        // A group can also have no test left, and then there is no name to look for.
        if (task.ToChange?.Group == null && !HasTest(applied.AppliedFilePath, testMethodName))
        {
            var missing = $"Generated test application reported success, but method '{testMethodName}' " +
                          $"was not found in '{applied.AppliedFilePath}'.";
            context.Project.Logger?.Warning(missing);
            return patch with
            {
                Problem = new PatchProblem(
                    TestFailureKind.Generation, "application", "generated_test_method_not_applied", missing, missing)
            };
        }

        context.Project.Logger?.Information(
            "Generated test method '{GeneratedTestMethodName}' applied to {AppliedFilePath}.",
            testMethodName,
            applied.AppliedFilePath);

        var check = options.ChecksBeforeBuild
            ? await compiler.ValidateAfterApplicationAsync(task.Candidate, before, cancellationToken)
            : RoslynGeneratedTestValidationResult.Skip(skipped);
        patch = patch with { Check = check };
        if (!check.Succeeded)
            context.Project.Logger?.Warning(
                "Roslyn validation reported diagnostics after generated test application. Summary={FailureSummary}",
                check.FailureSummary);

        var decision = RoslynPreBuildDecisionClassifier.Classify(check);
        if (decision.ShouldBuild) return patch;

        context.Project.Logger?.Warning(
            "Skipping real build validation because Roslyn pre-build gate found a high-confidence local generated-test defect. Reason={Reason}",
            decision.Reason);
        return patch with
        {
            Problem = new PatchProblem(
                TestFailureKind.Compilation,
                "roslyn-pre-build",
                decision.FailureClass?.ToString() ?? "roslyn_pre_build_rejected",
                decision.Reason,
                check.DescribeNewDiagnostics())
        };
    }

    /// <summary>Keeps the test file as the answer left it, for the record and for the next prompt.</summary>
    internal static async Task<ModelPatch> ReadFileAsync(
        ModelPatch patch, string? filePath, CancellationToken cancellationToken = default)
    {
        // Adding only a method reports no outcome.
        var applied = string.IsNullOrWhiteSpace(patch.ApplicationOutcome) ||
                      patch.ApplicationOutcome.Equals("Success", StringComparison.OrdinalIgnoreCase);
        if (!applied || string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return patch;

        return patch with
        {
            FilePath = Path.GetFullPath(filePath),
            FileContents = await File.ReadAllTextAsync(filePath, cancellationToken)
        };
    }

    private TestGenerationRequest CreateRequest(PatchTask task)
    {
        var request = approach.CreateGenerationRequest(new TestGenerationApproachContext
        {
            MethodContext = task.Candidate,
            Provider = options.Provider,
            Temperature = options.Temperature,
            StepErrorRetries = options.StepErrorRetries,
            StepRetryDelayMs = options.StepRetryDelayMs
        });
        return request with
        {
            Approach = options.Approach,
            MetricsPath = options.MetricsPath,
            ContextMode = options.ContextMode,
            Steps = options.Steps,
            ModelName = options.ModelName,
            Endpoint = options.Endpoint,
            Change = ChangeOf(task)
        };
    }

    private TestRepairRequest CreateRepairRequest(PatchTask task, PatchAttempt attempt, IReadOnlyList<TriedPatch> tried)
    {
        var (patch, feedback) = tried[^1];
        var request = approach.CreateRepairRequest(new TestRepairApproachContext
        {
            MethodContext = task.Candidate,
            GeneratedTest = patch.TestCode!,
            Reason = feedback.Reason,
            ErrorLogs = RepairNotes.Describe(feedback, options.MetricsPath),
            StructuredErrors = feedback.StructuredErrors,
            PriorAttemptsSummary = RepairNotes.SummarizeEarlier(tried),
            ModifiedTestFileContents = patch.FileContents,
            Provider = options.Provider,
            Temperature = options.Temperature,
            AttemptNumber = attempt.Number,
            StepErrorRetries = options.StepErrorRetries,
            StepRetryDelayMs = options.StepRetryDelayMs
        });
        return request with
        {
            Approach = options.Approach,
            MetricsPath = options.MetricsPath,
            ContextMode = options.ContextMode,
            Steps = options.Steps,
            ModelName = options.ModelName,
            Endpoint = options.Endpoint,
            Change = ChangeOf(task)
        };
    }

    private static TestChangeRequest? ChangeOf(PatchTask task)
    {
        return task.ToChange is { } test
            ? new TestChangeRequest(test, task.MayChange.Instruction, task.MayChange.Constraints)
            : null;
    }

    private static PatchProblem NoAnswer(string message)
    {
        return new PatchProblem(
            TestFailureKind.Generation, "generation", nameof(TestFailureKind.Generation), message, message);
    }

    private static bool HasTest(string? filePath, string testMethodName)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return false;

        return CSharpSyntaxTree.ParseText(File.ReadAllText(filePath)).GetCompilationUnitRoot()
            .DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Any(x => x.Identifier.Text == testMethodName);
    }
}
