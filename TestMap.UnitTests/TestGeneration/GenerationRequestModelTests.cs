using TestMap.Models.Configuration.AiProviders;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Services.TestGeneration;
using TestMap.Services.TestGeneration.TargetSelection;

namespace TestMap.UnitTests.TestGeneration;

public sealed class GenerationRequestModelTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public void TestGenerationRequest_DefaultsToConfiguredPipelineControls()
    {
        var request = CreateGenerationRequest();

        Assert.Equal(TestGenerationObjective.TestSuiteExpansion, request.Objective);
        Assert.Equal(TestGenerationApproach.MetricsDriven, request.Approach);
        Assert.Null(request.MetricsPath);
        Assert.Equal(GenerationContextMode.ChainedHistory, request.ContextMode);
        Assert.NotNull(request.Steps);
        Assert.True(request.Steps.EnableScenario);
        Assert.Null(request.ExperimentVariantId);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void TestRepairRequest_DefaultsToConfiguredPipelineControls()
    {
        var request = new TestRepairRequest
        {
            MethodBody = "public int Add(int x, int y) => x + y;",
            MethodName = "Add",
            GeneratedTest = "[Fact] public void Add_ReturnsSum() { }",
            TestClass = "public class CalculatorTests { }",
            TestFramework = "xUnit",
            TestDependencies = "using Xunit;",
            TestFileContents = "public class CalculatorTests { }",
            TestSupportContext = string.Empty,
            CoverageGapSummary = string.Empty,
            ErrorLogs = string.Empty,
            Provider = AiProvider.OpenAi
        };

        Assert.Equal(TestGenerationObjective.TestSuiteExpansion, request.Objective);
        Assert.Equal(TestGenerationApproach.MetricsDriven, request.Approach);
        Assert.Null(request.MetricsPath);
        Assert.Equal(GenerationContextMode.ChainedHistory, request.ContextMode);
        Assert.NotNull(request.Steps);
        Assert.True(request.Steps.EnableFinalTest);
        Assert.Null(request.ExperimentVariantId);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void GenerationStepMetadata_DefaultStatusIsExecuted()
    {
        var metadata = new GenerationStepMetadata
        {
            StepType = GenerationStepType.Scenario,
            Prompt = "prompt",
            Response = "response"
        };

        Assert.Equal(GenerationStepStatus.Executed, metadata.Status);
        Assert.Null(metadata.SkipReason);
    }

    private static TestGenerationRequest CreateGenerationRequest()
    {
        return new TestGenerationRequest
        {
            MethodBody = "public int Add(int x, int y) => x + y;",
            MethodName = "Add",
            MethodSignature = "public int Add(int x, int y)",
            ContainingClass = "public class Calculator { }",
            ExampleTest = "[Fact] public void Existing() { }",
            TestClass = "public class CalculatorTests { }",
            TestFileContents = "public class CalculatorTests { }",
            TestSupportContext = string.Empty,
            TestFramework = "xUnit",
            TestDependencies = "using Xunit;",
            CoverageGapSummary = string.Empty,
            Provider = AiProvider.OpenAi
        };
    }
}
