using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TestMap.App;
using TestMap.Models.Code;
using TestMap.Models.Configuration;
using TestMap.Models.Experiment;
using TestMap.Models.Testing;
using TestMap.Services.Experiment.Execution;
using TestMap.Services.Measurement;
using TestMap.Services.Tasks;
using TestMap.Services.TestExecution;
using TestMap.Services.TestGeneration.TargetSelection;
using TestMap.Services.TestGeneration.Validation;

namespace TestMap.Services.TestGeneration.Execution;

/// <summary>
/// Puts the test of a model into the checkout, and has it measured. What is special about a model's answer is here: reading it,
/// applying it, and the check before the build. <see cref="IPatchMeasurementService"/> does the rest, as it does for an agent.
/// </summary>
public sealed class GeneratedTestExecutionService(
    ProjectContext context,
    TestMapConfig config,
    IBuildTestService buildTest,
    IGeneratedTestApplicationService application,
    IRoslynGeneratedTestValidationService roslyn,
    IPatchMeasurementService measurement,
    IAttemptMetricComparisonService comparison) : IGeneratedTestExecutionService
{
    public async Task<GeneratedTestExecutionResult> ExecuteAsync(
        ITaskDefinition task,
        CandidateMethodContext candidate,
        string generatedTest,
        string testMethodName,
        int? experimentRunId = null,
        int? baselineTestRunId = null,
        int? attemptId = null,
        CancellationToken cancellationToken = default)
    {
        var result = new GeneratedTestExecutionResult
        {
            GeneratedTestCode = generatedTest,
            GeneratedTestMethodName = testMethodName,
            BaselineTestRunId = baselineTestRunId,
            Measurement = Failed(
                TestFailureKind.Generation, "generation", "generated_test_missing",
                "Generated test code or method name was missing.")
        };
        if (string.IsNullOrWhiteSpace(generatedTest) || string.IsNullOrWhiteSpace(testMethodName)) return result;

        try
        {
            return await ApplyAndMeasureAsync(
                task, candidate, result, experimentRunId, MemberAnalysisOrigin.LlmAttempt(attemptId), cancellationToken);
        }
        catch (Exception problem) when (problem is not OperationCanceledException)
        {
            context.Project.Logger?.Error(problem, "The generated test could not be tried.");
            return result with
            {
                Measurement = Failed(
                    TestFailureKind.Infrastructure, "execution", "unexpected_execution_exception",
                    "An unexpected exception occurred while executing the generated test.", problem.ToString())
            };
        }
    }

    private async Task<GeneratedTestExecutionResult> ApplyAndMeasureAsync(
        ITaskDefinition task,
        CandidateMethodContext candidate,
        GeneratedTestExecutionResult result,
        int? experimentRunId,
        MemberAnalysisOrigin origin,
        CancellationToken cancellationToken)
    {
        var checks = config.TestingConfig.GenerationConfig.Steps.EnableRoslynValidation;
        var before = checks
            ? await roslyn.CaptureBeforeAsync(candidate, cancellationToken)
            : RoslynGeneratedTestDiagnosticSnapshot.Skip("Roslyn validation is disabled by generation step configuration.");

        // An experiment measures each candidate once, before any attempt. The command for generating tests has no such run yet.
        if (result.BaselineTestRunId == null)
        {
            var run = await buildTest.BuildTestAsync(
                BuildTestRunRequest.CreateIteration(
                    candidate.TestProjectPath,
                    candidate.TargetBuildFramework,
                    candidate.ToTargetMemberDescriptor(),
                    string.IsNullOrWhiteSpace(candidate.SourceProjectPath) ? null : candidate.SourceProjectPath,
                    experimentRunId,
                    isMutationBaseline: true));
            result = result with { BaselineTestRunId = run.DbId > 0 ? run.DbId : null };
            if (run.Results.Count == 0 || run.FailureAnalysis != null)
                return result with
                {
                    Measurement = Failed(
                        TestFailureKind.Infrastructure,
                        run.FailureAnalysis?.Stage ?? "pre-integration-validation",
                        run.FailureAnalysis?.Category ?? "pre_integration_scoped_metrics_failed",
                        run.FailureAnalysis?.Summary ??
                        "Targeted pre-integration coverage/mutation validation failed before applying the generated test.",
                        run.FailureAnalysis?.Evidence)
                };
        }

        // An attempt that isn't measured has the values before it all the same.
        var metrics = await comparison.CompareAsync(
            candidate.Method.MemberId, result.BaselineTestRunId, null, cancellationToken);

        var applied = await application.ApplyAsync(
            candidate, result.GeneratedTestCode, result.GeneratedTestMethodName, task.MayChange.Executor, cancellationToken);
        result = result with
        {
            AppliedFilePath = applied.AppliedFilePath,
            PatchApplicationOutcome = applied.PatchApplicationOutcome,
            AppliedUsingCount = applied.AppliedUsingCount,
            AppliedHelperCount = applied.AppliedHelperCount
        };
        if (!applied.Success)
            return result with
            {
                Measurement = Failed(
                    TestFailureKind.Generation, "application", "generated_test_application_failed",
                    applied.ErrorMessage, applied.ErrorMessage) with { Metrics = metrics }
            };

        if (!AppliedTestMethodExists(applied.AppliedFilePath, result.GeneratedTestMethodName))
        {
            var missing = $"Generated test application reported success, but method '{result.GeneratedTestMethodName}' " +
                          $"was not found in '{applied.AppliedFilePath}'.";
            context.Project.Logger?.Warning(missing);
            return result with
            {
                Measurement = Failed(
                    TestFailureKind.Generation, "application", "generated_test_method_not_applied", missing, missing) with
                {
                    Metrics = metrics
                }
            };
        }

        context.Project.Logger?.Information(
            "Generated test method '{GeneratedTestMethodName}' applied to {AppliedFilePath}.",
            result.GeneratedTestMethodName,
            applied.AppliedFilePath);

        var check = checks
            ? await roslyn.ValidateAfterApplicationAsync(candidate, before, cancellationToken)
            : RoslynGeneratedTestValidationResult.Skip("Roslyn validation is disabled by generation step configuration.");
        result = result with { ApplicationSucceeded = true, Roslyn = check };
        if (!check.Succeeded)
            context.Project.Logger?.Warning(
                "Roslyn validation reported diagnostics after generated test application. Summary={FailureSummary}",
                check.FailureSummary);

        var decision = RoslynPreBuildDecisionClassifier.Classify(check);
        if (!decision.ShouldBuild)
        {
            context.Project.Logger?.Warning(
                "Skipping real build validation because Roslyn pre-build gate found a high-confidence local generated-test defect. Reason={Reason}",
                decision.Reason);
            return result with
            {
                Measurement = Failed(
                    TestFailureKind.Compilation,
                    "roslyn-pre-build",
                    decision.FailureClass?.ToString() ?? "roslyn_pre_build_rejected",
                    decision.Reason,
                    Format(check.NewDiagnostics)) with { Compiled = false, Metrics = metrics }
            };
        }

        var measured = await measurement.MeasureAsync(
            new PatchToMeasure
            {
                Task = task,
                Candidate = candidate,
                Origin = origin,
                BaselineTestRunId = result.BaselineTestRunId,
                ExperimentRunId = experimentRunId
            },
            cancellationToken);
        if (measured.Metrics.ImpactStatus == AttemptMetricComparison.NotMeasured.ImpactStatus)
            measured = measured with { Metrics = metrics };
        return result with
        {
            Measurement = measured,
            GeneratedTestExecutionTimeMs = measured.Run is { } tests
                ? ResolveGeneratedTestExecutionTimeMs(tests.Results, result.GeneratedTestMethodName)
                : null
        };
    }

    private static PatchMeasurement Failed(
        TestFailureKind kind, string stage, string category, string? summary, string? errors = null)
    {
        return new PatchMeasurement
        {
            Compiled = null,
            FailureKind = kind,
            FailureStage = stage,
            FailureCategory = category,
            FailureSummary = summary,
            Errors = errors
        };
    }

    internal static double? ResolveGeneratedTestExecutionTimeMs(
        IReadOnlyList<TestResultModel> results,
        string testMethodName)
    {
        if (results.Count == 0 || string.IsNullOrWhiteSpace(testMethodName))
            return null;

        var matching = results.Where(x =>
        {
            var name = x.TestName;
            var argumentsStart = name.IndexOf('(');
            if (argumentsStart >= 0)
                name = name[..argumentsStart];

            return string.Equals(name, testMethodName, StringComparison.OrdinalIgnoreCase)
                   || name.EndsWith("." + testMethodName, StringComparison.OrdinalIgnoreCase)
                   || name.EndsWith("+" + testMethodName, StringComparison.OrdinalIgnoreCase);
        }).ToList();

        return matching.Count == 0
            ? null
            : matching.Sum(x => x.Duration.TotalMilliseconds);
    }

    private static bool AppliedTestMethodExists(string? appliedFilePath, string testMethodName)
    {
        if (string.IsNullOrWhiteSpace(appliedFilePath) ||
            string.IsNullOrWhiteSpace(testMethodName) ||
            !File.Exists(appliedFilePath))
            return false;

        var root = CSharpSyntaxTree.ParseText(File.ReadAllText(appliedFilePath)).GetCompilationUnitRoot();
        return root.DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Any(x => string.Equals(x.Identifier.Text, testMethodName, StringComparison.Ordinal));
    }

    private static string Format(IReadOnlyList<RoslynDiagnosticSnapshot> diagnostics)
    {
        if (diagnostics.Count == 0) return string.Empty;

        return string.Join(
            Environment.NewLine,
            diagnostics.Select(x =>
                $"{x.Id} {x.Severity} {x.FilePath ?? string.Empty}({x.StartLine + 1},{x.StartColumn + 1}): {x.Message}"));
    }
}
