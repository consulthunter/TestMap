using TestMap.Models.Experiment;
using TestMap.Services.TestGeneration.Evidence;
using TestMap.Services.TestGeneration.Execution;
using TestMap.Services.TestGeneration.TargetSelection;

namespace TestMap.Services.TestGeneration.Validation;

public sealed class GenerationValidationService : IGenerationValidationService
{
    public GenerationValidationResult Validate(
        GeneratedTestExecutionResult execution,
        CandidateMethodContext context,
        GenerationEvidencePackage evidence)
    {
        var impact = EvaluationImpactPolicy.Evaluate(
            execution.AllTestsPassed,
            execution.CoverageImprovement,
            execution.MutationScoreImprovement);
        var coverageImproved = impact.CoverageImproved;
        var mutationImproved = impact.MutationImproved;
        var mutantKilled = mutationImproved;
        var usefulMetricSignal = coverageImproved || mutationImproved || mutantKilled;

        return new GenerationValidationResult
        {
            Outcome = ResolveOutcome(execution),
            FailureClass = ResolveFailureClass(execution),
            CodeExtracted = execution.CodeExtracted,
            MethodNameExtracted = execution.MethodNameExtracted,
            SyntaxValid = execution.SyntaxValid,
            CompilationSucceeded = execution.CompilationSucceeded,
            TestsExecuted = execution.TestsExecuted,
            AllTestsPassed = execution.AllTestsPassed,
            CoverageImproved = coverageImproved,
            MutationScoreImproved = mutationImproved,
            MutantKilled = mutantKilled,
            HasUsefulMetricSignal = usefulMetricSignal,
            ImpactEvaluable = impact.ImpactEvaluable,
            CoverageImprovement = execution.CoverageImprovement,
            MutationScoreImprovement = execution.MutationScoreImprovement,
            MetricsPath = evidence.MetricsPath,
            FailureStage = execution.FailureStage,
            FailureCategory = execution.FailureCategory,
            FailureSummary = execution.FailureSummary,
            RoslynValidationSucceeded = execution.RoslynValidationSucceeded,
            RoslynValidationSkipped = execution.RoslynValidationSkipped,
            RoslynDiagnosticsBefore = execution.RoslynDiagnosticsBefore,
            RoslynDiagnosticsAfter = execution.RoslynDiagnosticsAfter,
            NewRoslynDiagnostics = execution.NewRoslynDiagnostics
        };
    }

    private static GenerationValidationOutcome ResolveOutcome(GeneratedTestExecutionResult execution)
    {
        if (execution.CompilationSucceeded && execution.TestsExecuted && execution.AllTestsPassed)
            return GenerationValidationOutcome.Passed;

        if (execution.RoslynValidationSkipped && !execution.CompilationSucceeded && !execution.TestsExecuted)
            return GenerationValidationOutcome.Inconclusive;

        return GenerationValidationOutcome.Failed;
    }

    private static GenerationValidationFailureClass? ResolveFailureClass(GeneratedTestExecutionResult execution)
    {
        if (execution.CompilationSucceeded && execution.TestsExecuted && execution.AllTestsPassed)
            return null;

        if (execution.FailureStage == "application" ||
            execution.FailureCategory is "generated_test_method_not_applied" or "generated_test_application_failed")
            return GenerationValidationFailureClass.BadInsertion;

        if (string.Equals(execution.FailureStage, "roslyn-pre-build", StringComparison.Ordinal) &&
            Enum.TryParse<GenerationValidationFailureClass>(execution.FailureCategory, out var preBuildFailureClass))
            return preBuildFailureClass;

        if (!execution.SyntaxValid || execution.NewRoslynDiagnostics.Any(RoslynPreBuildDecisionClassifier.IsSyntaxDiagnostic))
            return GenerationValidationFailureClass.MalformedGeneratedCode;

        if (execution.RoslynValidationSkipped || execution.NewRoslynDiagnostics.Any(RoslynPreBuildDecisionClassifier.IsInfrastructureDiagnostic))
            return GenerationValidationFailureClass.Infrastructure;

        return execution.FailureKind switch
        {
            TestFailureKind.Runtime => GenerationValidationFailureClass.Runtime,
            TestFailureKind.Assertion => GenerationValidationFailureClass.Assertion,
            TestFailureKind.Infrastructure => GenerationValidationFailureClass.Infrastructure,
            TestFailureKind.Compilation => GenerationValidationFailureClass.CompilerSemantic,
            _ => execution.CompilationSucceeded
                ? null
                : GenerationValidationFailureClass.CompilerSemantic
        };
    }
}
