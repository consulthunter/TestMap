using TestMap.App;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Experiment;
using TestMap.Models.Configuration.AiProviders.Google;
using TestMap.Models.Configuration.AiProviders;
using TestMap.Models.Experiment;
using TestMap.Models.Results;
using TestMap.Rules;
using TestMap.Services.Configuration;
using TestMap.Services.Experiment.Execution;
using TestMap.Services.StaticAnalysis;
using TestMap.Services.Tasks;
using TestMap.Services.TestExecution;
using TestMap.Services.TestGeneration.Bootstrap;
using TestMap.Services.TestGeneration.Execution;
using TestMap.Services.TestGeneration.Strategies;
using TestMap.Services.TestGeneration.TargetSelection;
using TestMap.Services.TestGeneration.Validation;
using TestMap.Services.TestGeneration.Workspace;

namespace TestMap.Services.TestGeneration;

/// <summary>
/// Service for regular test generation using the shared decomposed pipeline.
/// Uses the configured AI provider to generate tests for low-coverage methods.
/// </summary>
public class GenerateTestService : IGenerateTestService
{
    private readonly ProjectContext _context;
    private readonly TestMapConfig _config;
    private readonly ITestGenerationPipelineService _pipelineService;
    private readonly ITestBootstrapService _testBootstrapService;
    private readonly IMethodSelectionService _methodSelectionService;
    private readonly IAnalyzeProjectService _analyzeProjectService;

    private readonly
        IReadOnlyDictionary<Models.Configuration.Testing.Generation.TestGenerationApproach, ITestGenerationApproach>
        _generationApproaches;

    private readonly IGeneratedTestExecutionService _generatedTestExecutionService;
    private readonly TaskCatalog _tasks;
    private readonly IGenerationWorkspaceService _workspace;

    public GenerateTestService(
        ProjectContext context,
        TestMapConfig config,
        ITestGenerationPipelineService pipelineService,
        ITestBootstrapService testBootstrapService,
        IMethodSelectionService methodSelectionService,
        IAnalyzeProjectService analyzeProjectService,
        IEnumerable<ITestGenerationApproach> generationApproaches,
        IGeneratedTestExecutionService generatedTestExecutionService,
        TaskCatalog tasks,
        IGenerationWorkspaceService workspace)
    {
        _context = context;
        _config = config;
        _pipelineService = pipelineService;
        _testBootstrapService = testBootstrapService;
        _methodSelectionService = methodSelectionService;
        _analyzeProjectService = analyzeProjectService;
        _generationApproaches = generationApproaches.ToDictionary(x => x.Strategy);
        _generatedTestExecutionService = generatedTestExecutionService;
        _tasks = tasks;
        _workspace = workspace;
    }

    public async Task GenerateTestAsync()
    {
        _context.Project.Logger?.Information("Starting test generation using decomposed pipeline...");

        var generationConfig = _config.TestingConfig.GenerationConfig;
        var provider = generationConfig.Provider;
        var budgetMode = generationConfig.BudgetMode;
        var temperature = generationConfig.Temperature;
        var stepErrorRetries = generationConfig.StepErrorRetries;
        var stepRetryDelayMs = generationConfig.StepRetryDelayMs;
        var generationApproach = ResolveGenerationApproach(generationConfig.Strategy);
        var task = _tasks.ForGenerateTests(_config);

        ValidateGenerationConfiguration(
            task,
            provider,
            generationConfig.Strategy,
            generationConfig.Executor,
            budgetMode,
            temperature,
            stepErrorRetries,
            stepRetryDelayMs);
        await _workspace.EnsureWorkspaceReadyAsync();
        try
        {
            if (await EnsureBootstrapInfrastructureAsync()) await _workspace.KeepChangesAsync();
            await GenerateTestsAsync(task, generationApproach);
        }
        finally
        {
            await _workspace.RestoreAsync();
        }
    }

    private async Task GenerateTestsAsync(ITaskDefinition task, ITestGenerationApproach generationApproach)
    {
        var generationConfig = _config.TestingConfig.GenerationConfig;
        var selectionConfig = CreateSelectionConfiguration(task);
        var candidateMethods = await _methodSelectionService.SelectCandidateMethodsAsync(selectionConfig);

        if (candidateMethods.Count == 0)
        {
            _context.Project.Logger?.Warning("No candidate methods were found for test generation.");
            return;
        }

        var successCount = 0;

        foreach (var candidateMethod in candidateMethods)
        {
            var methodContext = await _methodSelectionService.GetMethodContextAsync(
                candidateMethod.MemberId,
                testMemberId: candidateMethod.SubjectKind == SubjectKind.Test ? candidateMethod.ExistingTestMemberId : null);
            if (methodContext == null)
            {
                _context.Project.Logger?.Warning(
                    "Skipping method {MethodName} because context could not be resolved.",
                    candidateMethod.MethodName);
                continue;
            }

            if (generationApproach.ShouldSkipGeneration(methodContext))
            {
                _context.Project.Logger?.Information(
                    "Skipping method {MethodName} because the active generation strategy marked it as skip.",
                    candidateMethod.MethodName);
                continue;
            }

            var candidateInfo = ToCandidateMethodInfo(methodContext);

            var succeeded = await GenerateTestForMethodAsync(
                task,
                methodContext,
                candidateInfo,
                generationConfig.Provider,
                generationConfig.BudgetMode,
                generationConfig.Temperature,
                generationConfig.StepErrorRetries,
                generationConfig.StepRetryDelayMs,
                generationApproach);
            if (succeeded) successCount++;
        }

        _context.Project.Logger?.Information(
            "Test generation complete. Generated {SuccessCount} successful tests from {CandidateCount} candidates.",
            successCount,
            candidateMethods.Count);
    }

    /// <summary>
    /// Generates a test for a specific method using the decomposed pipeline with retry logic.
    /// </summary>
    private async Task<bool> GenerateTestForMethodAsync(
        ITaskDefinition task,
        CandidateMethodContext methodContext,
        CandidateMethodInfo method,
        AiProvider provider,
        Models.Configuration.Testing.Generation.GenerationBudgetMode budgetMode,
        double temperature,
        int stepErrorRetries,
        int stepRetryDelayMs,
        ITestGenerationApproach generationApproach,
        CancellationToken cancellationToken = default)
    {
        string? candidateTest = null;
        string? resultHistory = null;
        string? modifiedTestFileContents = null;
        GeneratedTestExecutionResult? previous = null;
        var generationConfig = _config.TestingConfig.GenerationConfig;
        var attempts = GenerationBudgetPlanner.Plan(budgetMode);

        foreach (var attempt in attempts)
        {
            _context.Project.Logger?.Information(
                "[Attempt {Attempt}/{AttemptCount}] Generating test for {MethodName} using {BudgetMode}",
                attempt.AttemptNumber,
                attempts.Count,
                method.MethodName,
                budgetMode);

            TestGenerationResult result;

            if (!attempt.IsRepair)
            {
                var request = generationApproach.CreateGenerationRequest(new TestGenerationApproachContext
                {
                    MethodContext = methodContext,
                    Provider = provider,
                    Temperature = temperature,
                    StepErrorRetries = stepErrorRetries,
                    StepRetryDelayMs = stepRetryDelayMs
                });

                result = await _pipelineService.GenerateTestAsync(
                    ApplyGenerationConfiguration(request, generationConfig),
                    cancellationToken);
            }
            else
            {
                var reason = previous == null
                    ? RepairReason.NotApplied
                    : previous.RepairReason;
                var repairRequest = generationApproach.CreateRepairRequest(new TestRepairApproachContext
                {
                    MethodContext = methodContext,
                    GeneratedTest = candidateTest ?? string.Empty,
                    Reason = reason,
                    ErrorLogs = DescribePrevious(reason, previous, generationConfig),
                    StructuredErrors = previous?.Measurement.StructuredErrors,
                    PriorConversationTranscript = resultHistory,
                    ModifiedTestFileContents = modifiedTestFileContents,
                    Provider = provider,
                    Temperature = temperature,
                    AttemptNumber = attempt.AttemptNumber,
                    StepErrorRetries = stepErrorRetries,
                    StepRetryDelayMs = stepRetryDelayMs
                });

                result = await _pipelineService.RepairTestAsync(
                    ApplyGenerationConfiguration(repairRequest, generationConfig),
                    cancellationToken);
            }

            if (!result.Success || string.IsNullOrWhiteSpace(result.GeneratedTest))
            {
                _context.Project.Logger?.Warning("Generation failed: {ErrorMessage}", result.ErrorMessage);
                await _workspace.RollbackChangesAsync(cancellationToken);
                continue;
            }

            candidateTest = result.GeneratedTest;
            previous = null;
            resultHistory = result.ConversationTranscript;
            var testMethodName = result.TestMethodName ?? Utilities.Utilities.ExtractTestMethodName(candidateTest);

            if (string.IsNullOrWhiteSpace(testMethodName))
            {
                _context.Project.Logger?.Warning(
                    "Generated test for {MethodName} did not include a detectable test method name.",
                    method.MethodName);
                await _workspace.RollbackChangesAsync(cancellationToken);
                continue;
            }

            _context.Project.Logger?.Information(
                "Generated test in {DurationSeconds:F2}s using {TotalTokens} tokens",
                result.TotalDurationSeconds,
                result.TotalTokens);

            var executionResult = await _generatedTestExecutionService.ExecuteAsync(
                task,
                methodContext,
                candidateTest,
                testMethodName,
                cancellationToken: cancellationToken);

            previous = executionResult;

            if (!executionResult.ApplicationSucceeded || !File.Exists(method.TestFilePath))
            {
                _context.Project.Logger?.Warning(
                    "Generated test for {MethodName} could not be applied or verified in {TestFilePath}. Reason={Reason}",
                    method.MethodName,
                    method.TestFilePath,
                    executionResult.Measurement.FailureSummary ?? executionResult.Measurement.Errors ?? "Application failed.");
                // Capture the post-patch file before rollback if compilation failed after successful
                // patch application, so the repair prompt can show the integrated state that failed.
                modifiedTestFileContents = await TryCapturePostPatchFileAsync(executionResult, cancellationToken);
                await _workspace.RollbackChangesAsync(cancellationToken);
                continue;
            }

            var measured = executionResult.Measurement;
            var rejection = task.RejectionReason(
                measured.Evidence, _config.TestingConfig.GenerationConfig.Acceptance);

            if (rejection == null)
            {
                _context.Project.Logger?.Information(
                    "Generated test accepted. BaselineCoverage={BaselineCoverage:P}, NewCoverage={NewCoverage:P}, MutationScoreChange={MutationScoreChange}",
                    method.BaselineCoverage,
                    measured.Metrics.CoverageAfter,
                    measured.Metrics.MutationScoreDelta);
                await _workspace.PersistAcceptedChangesAsync(
                    $"Add generated test for {method.MethodName}",
                    cancellationToken);
                return true;
            }

            _context.Project.Logger?.Warning(
                "Generated test for {MethodName} did not meet criteria. Reason={Reason}, Compiled={Compiled}, Passed={Passed}, CoverageImproved={CoverageImproved}, Baseline={BaselineCoverage:P}, Current={NewCoverage:P}",
                method.MethodName,
                rejection,
                measured.Compiled,
                measured.Passed,
                measured.Evidence.CoverageImproved,
                method.BaselineCoverage,
                measured.Metrics.CoverageAfter);

            // Capture post-patch file before rollback if compilation failed (for repair prompt).
            modifiedTestFileContents = await TryCapturePostPatchFileAsync(executionResult, cancellationToken);
            await _workspace.RollbackChangesAsync(cancellationToken);

            if (budgetMode == Models.Configuration.Testing.Generation.GenerationBudgetMode.PassAt1RepairAt5 &&
                RepairRules.IsFinished(
                    measured.Passed,
                    measured.Evidence.CoverageImproved || measured.Evidence.MutationScoreImproved,
                    generationConfig.ShowScoresInRepairs ?? true))
            {
                _context.Project.Logger?.Warning(
                    "The test for {MethodName} passes, so nothing is left to repair, and it isn't kept.", method.MethodName);
                return false;
            }
        }

        _context.Project.Logger?.Error(
            "Failed to generate a valid test for {MethodName} after {AttemptCount} attempts",
            method.MethodName,
            attempts.Count);
        return false;
    }

    private ExperimentConfig CreateSelectionConfiguration(ITaskDefinition task)
    {
        var generationConfig = _config.TestingConfig.GenerationConfig;
        var experimentConfig = _config.ExperimentConfig;
        var candidateLimit = generationConfig.TargetSelection.CandidateLimit;
        var bootstrapLimit = generationConfig.Bootstrap.InitialCandidateLimit;

        if (_context.TestBootstrapState != null && bootstrapLimit > 0)
            candidateLimit = candidateLimit > 0
                ? Math.Min(candidateLimit, bootstrapLimit)
                : bootstrapLimit;

        var gaps = generationConfig.TargetSelection.CandidateGaps;
        if (gaps.HasNumbers && _context.TestBootstrapState == null) candidateLimit = gaps.Total;

        return new ExperimentConfig
        {
            Task = task.Name,
            CandidateLimit = candidateLimit,
            CandidateGaps = gaps,
            CandidateCohort = new CandidateCohortConfig { RandomSeed = generationConfig.TargetSelection.RandomSeed },
            MinCoverageThreshold = experimentConfig.MinCoverageThreshold,
            MaxCoverageThreshold = experimentConfig.MaxCoverageThreshold,
            CandidateSelectionStrategy = generationConfig.TargetSelection.Strategy,
            Approaches = [generationConfig.Strategy]
        };
    }

    private ITestGenerationApproach ResolveGenerationApproach(
        Models.Configuration.Testing.Generation.TestGenerationApproach strategy)
    {
        if (_generationApproaches.TryGetValue(strategy, out var approach)) return approach;

        throw new InvalidOperationException($"No generation approach is registered for '{strategy}'.");
    }

    private void ValidateGenerationConfiguration(
        ITaskDefinition task,
        AiProvider provider,
        Models.Configuration.Testing.Generation.TestGenerationApproach approach,
        Models.Configuration.Testing.Generation.TestActionExecutorMode executor,
        Models.Configuration.Testing.Generation.GenerationBudgetMode budgetMode,
        double temperature,
        int stepErrorRetries,
        int stepRetryDelayMs)
    {
        ExperimentConfigurationValidator.ValidateGenerationConfig(task, approach, executor);

        _ = GenerationBudgetPlanner.Plan(budgetMode);

        if (temperature is < 0.0 or > 2.0)
            throw new InvalidOperationException(
                "TestingConfig.GenerationConfig.Temperature must be between 0.0 and 2.0.");

        if (stepErrorRetries < 0)
            throw new InvalidOperationException(
                "TestingConfig.GenerationConfig.StepErrorRetries must be greater than or equal to 0.");

        if (stepRetryDelayMs < 0)
            throw new InvalidOperationException(
                "TestingConfig.GenerationConfig.StepRetryDelayMs must be greater than or equal to 0.");

        var providerConfig = _config.AiProviderConfig.GetProviderConfig(provider);
        if (providerConfig == null) throw new InvalidOperationException($"Provider '{provider}' is not configured.");

        var validationError = AiProviderConfigurationRules.GetValidationError(providerConfig);
        if (!string.IsNullOrWhiteSpace(validationError)) throw new InvalidOperationException(validationError);
    }

    /// <returns>Whether a test project was added.</returns>
    private async Task<bool> EnsureBootstrapInfrastructureAsync()
    {
        if (!_config.TestingConfig.GenerationConfig.Bootstrap.Enabled) return false;

        var plan = await _testBootstrapService.EnsureBootstrapAsync();
        if (plan.Detection.ShouldBootstrap)
            _context.Project.Logger?.Information(
                "Bootstrapped test infrastructure for project with no existing tests: {TestProjectPath}",
                plan.ProjectBootstrap?.TestProjectPath);
        return plan.Detection.ShouldBootstrap;
    }

    /// <summary>
    /// Reads the current test file contents when a patch was applied but the build failed.
    /// This captures the post-patch state before the workspace rollback restores the original file,
    /// so the repair prompt can show the model the integrated state that failed to compile.
    /// Returns null if the failure was not a build failure or if the file cannot be read.
    /// </summary>
    private static async Task<string?> TryCapturePostPatchFileAsync(
        GeneratedTestExecutionResult executionResult,
        CancellationToken cancellationToken)
    {
        if (executionResult.Measurement.FailureStage != "build") return null;
        if (string.IsNullOrWhiteSpace(executionResult.AppliedFilePath)) return null;
        if (!File.Exists(executionResult.AppliedFilePath)) return null;

        return await File.ReadAllTextAsync(executionResult.AppliedFilePath, cancellationToken);
    }

    private static string DescribePrevious(
        RepairReason reason,
        GeneratedTestExecutionResult? previous,
        Models.Configuration.Testing.Generation.GenerationConfig config)
    {
        if (previous == null) return "The answer held no test with a method name that could be read.";

        if (reason == RepairReason.PassedWithoutGain)
            return RepairInstructions.Unimproved(
                config.Strategy == Models.Configuration.Testing.Generation.TestGenerationApproach.Naive
                    ? null
                    : config.MetricsPath,
                previous.Measurement.Metrics.CoverageBefore,
                previous.Measurement.Metrics.CoverageAfter,
                previous.Measurement.Metrics.MutationScoreBefore,
                previous.Measurement.Metrics.MutationScoreAfter);

        return new[] { previous.Measurement.Errors, previous.Measurement.FailureSummary }
            .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "No message was recorded.";
    }

    private static CandidateMethodInfo ToCandidateMethodInfo(CandidateMethodContext context)
    {
        return new CandidateMethodInfo(
            context.Method.MethodName,
            context.MethodSignature,
            context.Method.SourceCode,
            context.ContainingClass,
            context.TestClassName,
            context.TestFilePath,
            context.SourceProjectPath,
            context.TestProjectPath,
            context.TargetBuildFramework,
            context.SolutionFilePath,
            context.ExampleTest,
            context.TestClass,
            context.TestFileContents,
            context.TestSupportContext,
            context.TestFramework,
            context.TestDependencies,
            context.CoverageGapSummary,
            context.MutationSummary,
            context.Method.BaselineCoverage);
    }

    private static TestGenerationRequest ApplyGenerationConfiguration(
        TestGenerationRequest request,
        Models.Configuration.Testing.Generation.GenerationConfig generationConfig)
    {
        return new TestGenerationRequest
        {
            Approach = generationConfig.Strategy,
            MetricsPath = generationConfig.Strategy == Models.Configuration.Testing.Generation.TestGenerationApproach.Naive
                ? null
                : generationConfig.MetricsPath,
            ContextMode = generationConfig.ContextMode,
            Steps = generationConfig.Steps,
            MethodBody = request.MethodBody,
            MethodName = request.MethodName,
            MethodSignature = request.MethodSignature,
            ContainingClass = request.ContainingClass,
            SourceFilePath = request.SourceFilePath,
            SourceProjectPath = request.SourceProjectPath,
            SolutionFilePath = request.SolutionFilePath,
            SourceStartLine = request.SourceStartLine,
            SourceEndLine = request.SourceEndLine,
            SourceStartPosition = request.SourceStartPosition,
            SourceEndPosition = request.SourceEndPosition,
            ExistingTestFilePath = request.ExistingTestFilePath,
            ExistingTestStartLine = request.ExistingTestStartLine,
            ExistingTestEndLine = request.ExistingTestEndLine,
            ExampleTest = request.ExampleTest,
            TestClass = request.TestClass,
            TestFileContents = request.TestFileContents,
            TestSupportContext = request.TestSupportContext,
            TestFramework = request.TestFramework,
            TestDependencies = request.TestDependencies,
            CoverageGapSummary = request.CoverageGapSummary,
            MutationSummary = request.MutationSummary,
            ConstructorSignatures = request.ConstructorSignatures,
            AccessPathSummary = request.AccessPathSummary,
            UseStructuredPatchOutput = request.UseStructuredPatchOutput,
            TestProjectPath = request.TestProjectPath,
            Provider = request.Provider,
            Temperature = request.Temperature,
            StepErrorRetries = request.StepErrorRetries,
            StepRetryDelayMs = request.StepRetryDelayMs
        };
    }

    private static TestRepairRequest ApplyGenerationConfiguration(
        TestRepairRequest request,
        Models.Configuration.Testing.Generation.GenerationConfig generationConfig)
    {
        return new TestRepairRequest
        {
            Approach = generationConfig.Strategy,
            MetricsPath = generationConfig.Strategy == Models.Configuration.Testing.Generation.TestGenerationApproach.Naive
                ? null
                : generationConfig.MetricsPath,
            ContextMode = generationConfig.ContextMode,
            Steps = generationConfig.Steps,
            MethodBody = request.MethodBody,
            MethodName = request.MethodName,
            GeneratedTest = request.GeneratedTest,
            TestClass = request.TestClass,
            TestFramework = request.TestFramework,
            TestDependencies = request.TestDependencies,
            TestFileContents = request.TestFileContents,
            TestSupportContext = request.TestSupportContext,
            CoverageGapSummary = request.CoverageGapSummary,
            MutationSummary = request.MutationSummary,
            ConstructorSignatures = request.ConstructorSignatures,
            AccessPathSummary = request.AccessPathSummary,
            UseStructuredPatchOutput = request.UseStructuredPatchOutput,
            Reason = request.Reason,
            ErrorLogs = request.ErrorLogs,
            StructuredErrors = request.StructuredErrors,
            PriorConversationTranscript = request.PriorConversationTranscript,
            PriorAttemptsSummary = request.PriorAttemptsSummary,
            ModifiedTestFileContents = request.ModifiedTestFileContents,
            Provider = request.Provider,
            Temperature = request.Temperature,
            AttemptNumber = request.AttemptNumber,
            StepErrorRetries = request.StepErrorRetries,
            StepRetryDelayMs = request.StepRetryDelayMs
        };
    }
}

/// <summary>
/// Information about a candidate method for test generation.
/// </summary>
internal record CandidateMethodInfo(
    string MethodName,
    string MethodSignature,
    string MethodBody,
    string ContainingClass,
    string TestClassName,
    string TestFilePath,
    string SourceProjectPath,
    string TestProjectPath,
    string TargetBuildFramework,
    string SolutionFilePath,
    string ExampleTest,
    string TestClass,
    string TestFileContents,
    string TestSupportContext,
    string TestFramework,
    string TestDependencies,
    string CoverageGapSummary,
    string MutationSummary,
    double? BaselineCoverage
);
