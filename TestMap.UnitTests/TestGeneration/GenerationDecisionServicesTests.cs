using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Rules;
using TestMap.Services.Tasks;
using TestMap.Services.TestGeneration.Execution;
using TestMap.Services.TestGeneration.TargetSelection;
using TestMap.Services.TestGeneration.Validation;

namespace TestMap.UnitTests.TestGeneration;

public sealed class GenerationDecisionServicesTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public void Validation_RecordsCompilationPassingAndCoverageSignal()
    {
        var service = new GenerationValidationService();

        var result = service.Validate(
            new GeneratedTestExecutionResult
            {
                CodeExtracted = true,
                MethodNameExtracted = true,
                SyntaxValid = true,
                CompilationSucceeded = true,
                TestsExecuted = true,
                AllTestsPassed = true,
                CoverageImprovement = 0.12
            },
            null!,
            MetricsDrivenPath.Coverage);

        Assert.True(result.CodeExtracted);
        Assert.True(result.CompilationSucceeded);
        Assert.True(result.AllTestsPassed);
        Assert.True(result.CoverageImproved);
        Assert.Equal(GenerationValidationOutcome.Passed, result.Outcome);
        Assert.Null(result.FailureClass);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Validation_ClassifiesRoslynInfrastructureDiagnosticsAsLowConfidence()
    {
        var service = new GenerationValidationService();

        var result = service.Validate(
            new GeneratedTestExecutionResult
            {
                CodeExtracted = true,
                MethodNameExtracted = true,
                SyntaxValid = true,
                CompilationSucceeded = false,
                TestsExecuted = false,
                AllTestsPassed = false,
                RoslynValidationSucceeded = false,
                RoslynValidationSkipped = false,
                NewRoslynDiagnostics =
                [
                    new RoslynDiagnosticSnapshot
                    {
                        Id = "CS0518",
                        Severity = "Error",
                        Message = "Predefined type 'System.Object' is not defined or imported.",
                        FilePath = "CalculatorTests.cs"
                    }
                ],
                FailureKind = TestFailureKind.Compilation
            },
            null!,
            MetricsDrivenPath.Coverage);

        Assert.Equal(GenerationValidationOutcome.Failed, result.Outcome);
        Assert.Equal(GenerationValidationFailureClass.Infrastructure, result.FailureClass);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Validation_ClassifiesApplicationFailureAsBadInsertion()
    {
        var service = new GenerationValidationService();

        var result = service.Validate(
            new GeneratedTestExecutionResult
            {
                CodeExtracted = true,
                MethodNameExtracted = true,
                SyntaxValid = true,
                ApplicationSucceeded = false,
                CompilationSucceeded = false,
                FailureStage = "application",
                FailureCategory = "generated_test_method_not_applied",
                FailureKind = TestFailureKind.Generation
            },
            null!,
            MetricsDrivenPath.Coverage);

        Assert.Equal(GenerationValidationOutcome.Failed, result.Outcome);
        Assert.Equal(GenerationValidationFailureClass.BadInsertion, result.FailureClass);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Validation_KeepsTheFailureClassOfTheCheckBeforeTheBuild()
    {
        var service = new GenerationValidationService();

        var result = service.Validate(
            new GeneratedTestExecutionResult
            {
                CodeExtracted = true,
                MethodNameExtracted = true,
                SyntaxValid = true,
                CompilationSucceeded = false,
                TestsExecuted = false,
                AllTestsPassed = false,
                RoslynValidationSucceeded = false,
                FailureKind = TestFailureKind.Compilation,
                FailureStage = "roslyn-pre-build",
                FailureCategory = GenerationValidationFailureClass.MalformedGeneratedCode.ToString()
            },
            null!,
            MetricsDrivenPath.Coverage);

        Assert.Equal(GenerationValidationOutcome.Failed, result.Outcome);
        Assert.Equal(GenerationValidationFailureClass.MalformedGeneratedCode, result.FailureClass);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Validation_DoesNotTreatSelectedAccessPathAsExecutionConstraint()
    {
        var service = new GenerationValidationService();

        var result = service.Validate(
            new GeneratedTestExecutionResult
            {
                GeneratedTestCode = "public void Generated() { var sut = new TargetService(); sut.Target(); }",
                CodeExtracted = true,
                MethodNameExtracted = true,
                SyntaxValid = true,
                CompilationSucceeded = true,
                TestsExecuted = true,
                AllTestsPassed = true,
                CoverageImprovement = 0.12
            },
            CreateContextWithAccessPath(MemberVisibility.Private, TestAccessStrategy.PublicCallerPath),
            MetricsDrivenPath.Coverage);

        Assert.Equal(GenerationValidationOutcome.Passed, result.Outcome);
        Assert.Null(result.FailureClass);

        Assert.True(new AddTestsTask().Judge(result.ToEvidence()).Succeeded);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Acceptance_RejectsWhenRequiredCoverageDeltaIsMissing()
    {
        var reason = new AddTestsTask().RejectionReason(
            new GenerationValidationResult
            {
                CompilationSucceeded = true,
                TestsExecuted = true,
                AllTestsPassed = true,
                CoverageImproved = true,
                CoverageImprovement = 0.01
            }.ToEvidence(),
            new TestAcceptanceConfig
            {
                RequireCompilationSuccess = true,
                RequireTestsToRun = true,
                RequireAllTestsPass = true,
                RequireCoverageImprovement = true,
                MinCoverageImprovement = 0.05
            });

        Assert.Equal("Coverage did not improve enough.", reason);
    }

    /// <summary>By default a test that kills a mutant is kept too, when the coverage was complete already.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(null, false, true, null)]
    [InlineData(null, true, false, null)]
    [InlineData(null, false, false, "Neither coverage nor the mutation score improved.")]
    [InlineData(true, false, true, "Coverage did not improve.")]
    [InlineData(true, true, false, null)]
    [InlineData(false, false, false, null)]
    public void Acceptance_WantsWhatTheConfigAsksFor(
        bool? requireCoverage, bool coverageImproved, bool mutationScoreImproved, string? expected)
    {
        var attempt = new AttemptEvidence
        {
            Compiled = true, TestsRan = true, AllTestsPassed = true, Measured = true,
            CoverageImproved = coverageImproved, CoverageChange = coverageImproved ? 0.1 : 0,
            MutationScoreImproved = mutationScoreImproved, MutationScoreChange = mutationScoreImproved ? 5 : 0
        };

        Assert.Equal(expected, new AddTestsTask().RejectionReason(
            attempt, new TestAcceptanceConfig { RequireCoverageImprovement = requireCoverage }));
    }

    private static CandidateMethodContext CreateContextWithAccessPath(
        MemberVisibility visibility,
        TestAccessStrategy strategy)
    {
        return new CandidateMethodContext
        {
            Method = new CandidateMethod
            {
                MemberId = 10,
                MethodName = "Target",
                SourceCode = "private int Target() => 1;",
                Signature = "private int Target()",
                BaselineCoverage = 0
            },
            MethodSignature = "private int Target()",
            ContainingClass = "public class TargetService { private int Target() => 1; public int PublicTarget() => Target(); }",
            TestNamespace = "Source.Tests",
            TestClassName = "TargetServiceTests",
            TestFilePath = "TargetServiceTests.cs",
            SourceFilePath = "TargetService.cs",
            SourceLocation = new CandidateSourceLocation
            {
                SourceFilePath = "TargetService.cs",
                StartLine = 1,
                EndLine = 1
            },
            SourceProjectPath = "Source.csproj",
            TestProjectPath = "Source.Tests.csproj",
            TargetBuildFramework = "net10.0",
            SolutionFilePath = "Source.sln",
            ExampleTest = string.Empty,
            TestClass = string.Empty,
            TestFileContents = string.Empty,
            TestSupportContext = string.Empty,
            TestFramework = "xUnit",
            TestDependencies = string.Empty,
            CoverageGapSummary = string.Empty,
            MutationSummary = string.Empty,
            Testability = new SourceMemberTestability
            {
                SourceMemberId = 10,
                Visibility = visibility,
                TestMappings = [],
                AccessPaths =
                [
                    new AccessPath
                    {
                        TargetMemberId = 10,
                        EntrypointMemberId = 12,
                        PathMemberIds = [12, 10],
                        Strategy = strategy,
                        IsLegalFromTest = true,
                        RequiresReflection = false
                    }
                ],
                EvidenceStatuses = [TestEvidenceStatus.IndirectlyMappedToTest],
                SetupBindings = []
            }
        };
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Acceptance_AcceptsWhenConfiguredRequirementsPass()
    {
        var reason = new AddTestsTask().RejectionReason(
            new GenerationValidationResult
            {
                CompilationSucceeded = true,
                TestsExecuted = true,
                AllTestsPassed = true,
                CoverageImproved = true,
                CoverageImprovement = 0.06
            }.ToEvidence(),
            new TestAcceptanceConfig
            {
                RequireCompilationSuccess = true,
                RequireTestsToRun = true,
                RequireAllTestsPass = true,
                RequireCoverageImprovement = true,
                MinCoverageImprovement = 0.05
            });

        Assert.Null(reason);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(false, false, false, false, GeneratedTestClassification.ValidationFailed)]
    [InlineData(true, true, true, true, GeneratedTestClassification.ValidatedEvidencePositive)]
    [InlineData(true, true, false, true, GeneratedTestClassification.FailedEvidencePositive)]
    [InlineData(true, true, true, false, GeneratedTestClassification.ValidatedLowImpact)]
    [InlineData(true, false, false, false, GeneratedTestClassification.ValidationFailed)]
    public void Classification_MapsValidationFactsToGeneratedTestClassification(
        bool compiled,
        bool testsExecuted,
        bool passed,
        bool metricSignal,
        GeneratedTestClassification expected)
    {
        var verdict = new AddTestsTask().Judge(new GenerationValidationResult
        {
            CompilationSucceeded = compiled,
            TestsExecuted = testsExecuted,
            AllTestsPassed = passed,
            MutationScoreImproved = metricSignal,
            ImpactEvaluable = true
        }.ToEvidence());

        Assert.Equal(expected, verdict.Outcome);
        Assert.Equal(passed && metricSignal, verdict.Succeeded);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Classification_PassingWithoutComparableMetrics_IsImpactUnknown()
    {
        var verdict = new AddTestsTask().Judge(new GenerationValidationResult
        {
            CompilationSucceeded = true,
            TestsExecuted = true,
            AllTestsPassed = true,
            ImpactEvaluable = false
        }.ToEvidence());

        Assert.Equal(GeneratedTestClassification.ValidatedImpactUnknown, verdict.Outcome);
    }
}
