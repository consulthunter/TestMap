using TestMap.Services.TestGeneration.Validation;

namespace TestMap.UnitTests.TestGeneration;

public sealed class RoslynPreBuildDecisionClassifierTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public void Classify_AllowsBuildWhenRoslynValidationWasSkipped()
    {
        var decision = RoslynPreBuildDecisionClassifier.Classify(
            RoslynGeneratedTestValidationResult.Skip("Roslyn disabled."));

        Assert.True(decision.ShouldBuild);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Classify_AllowsBuildWhenNoNewRoslynErrorsExist()
    {
        var decision = RoslynPreBuildDecisionClassifier.Classify(ValidationWithNewDiagnostics(
            new RoslynDiagnosticSnapshot
            {
                Id = "CS0168",
                Severity = "Warning",
                Message = "The variable 'unused' is declared but never used.",
                FilePath = "CalculatorTests.cs"
            }));

        Assert.True(decision.ShouldBuild);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("CS0518", "Predefined type 'System.Object' is not defined or imported.")]
    [InlineData("CS0103", "The name 'Assert' does not exist in the current context.")]
    [InlineData("CS0246", "The type or namespace name 'FactAttribute' could not be found.")]
    public void Classify_AllowsBuildForInfrastructureOrTestFrameworkDesignTimeErrors(
        string diagnosticId,
        string message)
    {
        var decision = RoslynPreBuildDecisionClassifier.Classify(ValidationWithNewDiagnostics(
            new RoslynDiagnosticSnapshot
            {
                Id = diagnosticId,
                Severity = "Error",
                Message = message,
                FilePath = "CalculatorTests.cs"
            }));

        Assert.True(decision.ShouldBuild);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Classify_SkipsBuildForMalformedGeneratedCode()
    {
        var decision = RoslynPreBuildDecisionClassifier.Classify(ValidationWithNewDiagnostics(
            new RoslynDiagnosticSnapshot
            {
                Id = "CS1002",
                Severity = "Error",
                Message = "; expected",
                FilePath = "CalculatorTests.cs"
            }));

        Assert.False(decision.ShouldBuild);
        Assert.Equal(GenerationValidationFailureClass.MalformedGeneratedCode, decision.FailureClass);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Classify_SkipsBuildForGeneratedCodeLocalSemanticErrors()
    {
        var decision = RoslynPreBuildDecisionClassifier.Classify(ValidationWithNewDiagnostics(
            new RoslynDiagnosticSnapshot
            {
                Id = "CS0246",
                Severity = "Error",
                Message = "The type or namespace name 'MissingProductionType' could not be found.",
                FilePath = "CalculatorTests.cs"
            }));

        Assert.False(decision.ShouldBuild);
        Assert.Equal(GenerationValidationFailureClass.CompilerSemantic, decision.FailureClass);
    }

    private static RoslynGeneratedTestValidationResult ValidationWithNewDiagnostics(
        params RoslynDiagnosticSnapshot[] diagnostics)
    {
        return new RoslynGeneratedTestValidationResult
        {
            Succeeded = diagnostics.All(x => x.Severity != "Error"),
            Before = new RoslynGeneratedTestDiagnosticSnapshot
            {
                Captured = true,
                DocumentPath = "CalculatorTests.cs",
                Diagnostics = []
            },
            After = new RoslynGeneratedTestDiagnosticSnapshot
            {
                Captured = true,
                DocumentPath = "CalculatorTests.cs",
                Diagnostics = diagnostics
            },
            NewDiagnostics = diagnostics
        };
    }
}
