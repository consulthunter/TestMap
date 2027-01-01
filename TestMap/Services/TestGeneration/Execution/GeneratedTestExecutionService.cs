using TestMap.App;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Models.Results;
using TestMap.Models.Testing;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TestMap.Models.Code;
using TestMap.Rules;
using TestMap.Services.Experiment.Execution;
using TestMap.Services.StaticAnalysis;
using TestMap.Services.StaticAnalysis.Enrichment;
using TestMap.Services.TestExecution;
using TestMap.Services.TestGeneration;
using TestMap.Services.TestGeneration.TargetSelection;
using TestMap.Services.TestGeneration.Validation;
using TestMap.Persistence.Ef.Repositories.Testing;
using TestMap.Persistence.Ef.Repositories.MutationTesting;
using TestMap.Persistence.Ef.Repositories.Code;

namespace TestMap.Services.TestGeneration.Execution;

public sealed class GeneratedTestExecutionService : IGeneratedTestExecutionService
{
    private readonly ProjectContext _context;
    private readonly TestMapConfig _config;
    private readonly BuildTestService _buildTestService;
    private readonly IGeneratedTestApplicationService _applicationService;
    private readonly IAnalyzeProjectService _analyzeProjectService;
    private readonly ICodeMetricsService _codeMetricsService;
    private readonly IRoslynGeneratedTestValidationService _roslynValidationService;
    private readonly ITestSmellService _testSmellService;
    private readonly TestRunRepository _testRunRepository;
    private readonly MutationTestingReportRepository _mutationTestingReportRepository;
    private readonly MemberRepository _memberRepository;
    private readonly IAttemptMetricComparisonService _metricComparisonService;
    private readonly TestAssertionStrengthRepository _assertionStrengthRepository;

    public GeneratedTestExecutionService(
        ProjectContext context,
        TestMapConfig config,
        BuildTestService buildTestService,
        IGeneratedTestApplicationService applicationService,
        IAnalyzeProjectService analyzeProjectService,
        ICodeMetricsService codeMetricsService,
        IRoslynGeneratedTestValidationService roslynValidationService,
        ITestSmellService testSmellService,
        TestRunRepository testRunRepository,
        MutationTestingReportRepository mutationTestingReportRepository,
        MemberRepository memberRepository,
        IAttemptMetricComparisonService metricComparisonService,
        TestAssertionStrengthRepository assertionStrengthRepository)
    {
        _context = context;
        _config = config;
        _buildTestService = buildTestService;
        _applicationService = applicationService;
        _analyzeProjectService = analyzeProjectService;
        _codeMetricsService = codeMetricsService;
        _roslynValidationService = roslynValidationService;
        _testSmellService = testSmellService;
        _testRunRepository = testRunRepository;
        _mutationTestingReportRepository = mutationTestingReportRepository;
        _memberRepository = memberRepository;
        _metricComparisonService = metricComparisonService;
        _assertionStrengthRepository = assertionStrengthRepository;
    }

    public async Task<GeneratedTestExecutionResult> ExecuteAsync(
        CandidateMethodContext context,
        string generatedTest,
        string testMethodName,
        TestActionExecutorMode mode,
        int? experimentRunId = null,
        int? baselineTestRunId = null,
        int? attemptId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(generatedTest) || string.IsNullOrWhiteSpace(testMethodName))
        {
            return new GeneratedTestExecutionResult
            {
                GeneratedTestCode = generatedTest,
                GeneratedTestMethodName = testMethodName,
                CodeExtracted = !string.IsNullOrWhiteSpace(generatedTest),
                MethodNameExtracted = !string.IsNullOrWhiteSpace(testMethodName),
                BaselineCoverage = null,
                FailureKind = TestFailureKind.Generation,
                FailureStage = "generation",
                FailureCategory = "generated_test_missing",
                FailureSummary = "Generated test code or method name was missing."
            };
        }

        var origin = MemberAnalysisOrigin.LlmAttempt(attemptId);
        try
        {
            var roslynBefore = _config.TestingConfig.GenerationConfig.Steps.EnableRoslynValidation
                ? await _roslynValidationService.CaptureBeforeAsync(context, cancellationToken)
                : RoslynGeneratedTestDiagnosticSnapshot.Skip("Roslyn validation is disabled by generation step configuration.");

            BaselineMeasurement baseline;
            if (baselineTestRunId.HasValue)
            {
                // Experiments measure each candidate once before either lane runs; the
                // orchestrator has already confirmed this baseline is usable.
                var shared = await _metricComparisonService.CompareAsync(
                    context.Method.MemberId,
                    baselineTestRunId,
                    null,
                    cancellationToken);
                baseline = new BaselineMeasurement(
                    baselineTestRunId,
                    shared.CoverageBefore,
                    shared.MutationScoreBefore,
                    await _metricComparisonService.GetTestOutcomesAsync(baselineTestRunId, cancellationToken));
            }
            else
            {
                var baselineRun = await RunScopedValidationMetricsAsync(
                    context,
                    experimentRunId,
                    isMutationBaseline: true);
                int? baselineRunId = baselineRun.DbId > 0 ? baselineRun.DbId : null;
                if (!IsUsableValidationRun(baselineRun))
                {
                    return new GeneratedTestExecutionResult
                    {
                        GeneratedTestCode = generatedTest,
                        GeneratedTestMethodName = testMethodName,
                        CodeExtracted = true,
                        MethodNameExtracted = true,
                        BaselineCoverage = ResolveScopedMethodCoverage(baselineRun),
                        BaselineMutationScore = baselineRun.MutationScore,
                        BaselineTestRunId = baselineRunId,
                        FailureKind = TestFailureKind.Infrastructure,
                        RuntimeErrors = baselineRun.FailureAnalysis?.Evidence,
                        ErrorLogs = baselineRun.FailureAnalysis?.Evidence,
                        FailureStage = baselineRun.FailureAnalysis?.Stage ?? "pre-integration-validation",
                        FailureCategory = baselineRun.FailureAnalysis?.Category ?? "pre_integration_scoped_metrics_failed",
                        FailureSummary = baselineRun.FailureAnalysis?.Summary ??
                                         "Targeted pre-integration coverage/mutation validation failed before applying the generated test."
                    };
                }

                if (baselineRun is GeneratedTestRunModel { MethodCoverage: null } generatedBaselineRun)
                    _context.Project.Logger?.Warning(
                        "Target method coverage was unavailable for the pre-integration run. Status={CoverageStatus}; Reason={CoverageReason}. " +
                        "Validation will continue and coverage deltas will remain unavailable unless both paired measurements resolve.",
                        generatedBaselineRun.MethodCoverageStatus,
                        generatedBaselineRun.MethodCoverageReason);

                baseline = new BaselineMeasurement(
                    baselineRunId,
                    ResolveScopedMethodCoverage(baselineRun),
                    baselineRun.MutationScore,
                    baselineRun.Results.Select(x => new TestOutcome(x.TestName, x.Outcome)).ToList());
            }

            var actionResult = await _applicationService.ApplyAsync(
                context,
                generatedTest,
                testMethodName,
                mode,
                cancellationToken);

            if (!actionResult.Success)
            {
                return new GeneratedTestExecutionResult
                {
                    GeneratedTestCode = generatedTest,
                    GeneratedTestMethodName = testMethodName,
                    CodeExtracted = true,
                    MethodNameExtracted = true,
                    ApplicationSucceeded = false,
                    BaselineCoverage = baseline.Coverage,
                    BaselineMutationScore = baseline.MutationScore,
                    BaselineTestRunId = baseline.TestRunId,
                    ActionKind = actionResult.ActionKind,
                    PatchApplicationOutcome = actionResult.PatchApplicationOutcome,
                    AppliedUsingCount = actionResult.AppliedUsingCount,
                    AppliedHelperCount = actionResult.AppliedHelperCount,
                    FailureKind = TestFailureKind.Generation,
                    FailureStage = "application",
                    FailureCategory = "generated_test_application_failed",
                    FailureSummary = actionResult.ErrorMessage,
                    ErrorLogs = actionResult.ErrorMessage
                };
            }

            if (!AppliedTestMethodExists(actionResult.AppliedFilePath, testMethodName))
            {
                var errorMessage =
                    $"Generated test application reported success, but method '{testMethodName}' was not found in '{actionResult.AppliedFilePath}'.";
                _context.Project.Logger?.Warning(errorMessage);

                return new GeneratedTestExecutionResult
                {
                    GeneratedTestCode = generatedTest,
                    GeneratedTestMethodName = testMethodName,
                    CodeExtracted = true,
                    MethodNameExtracted = true,
                    ApplicationSucceeded = false,
                    AppliedFilePath = actionResult.AppliedFilePath,
                    ActionKind = actionResult.ActionKind,
                    PatchApplicationOutcome = actionResult.PatchApplicationOutcome,
                    AppliedUsingCount = actionResult.AppliedUsingCount,
                    AppliedHelperCount = actionResult.AppliedHelperCount,
                    BaselineCoverage = baseline.Coverage,
                    BaselineMutationScore = baseline.MutationScore,
                    BaselineTestRunId = baseline.TestRunId,
                    FailureKind = TestFailureKind.Generation,
                    FailureStage = "application",
                    FailureCategory = "generated_test_method_not_applied",
                    FailureSummary = errorMessage,
                    ErrorLogs = errorMessage
                };
            }

            _context.Project.Logger?.Information(
                "Generated test method '{GeneratedTestMethodName}' applied to {AppliedFilePath}.",
                testMethodName,
                actionResult.AppliedFilePath);

            var roslynValidation = _config.TestingConfig.GenerationConfig.Steps.EnableRoslynValidation
                ? await _roslynValidationService.ValidateAfterApplicationAsync(
                    context,
                    roslynBefore,
                    cancellationToken)
                : RoslynGeneratedTestValidationResult.Skip("Roslyn validation is disabled by generation step configuration.");

            if (!roslynValidation.Succeeded)
                _context.Project.Logger?.Warning(
                    "Roslyn validation reported diagnostics after generated test application. Summary={FailureSummary}",
                    roslynValidation.FailureSummary);

            var preBuildDecision = RoslynPreBuildDecisionClassifier.Classify(roslynValidation);
            if (!preBuildDecision.ShouldBuild)
            {
                _context.Project.Logger?.Warning(
                    "Skipping real build validation because Roslyn pre-build gate found a high-confidence local generated-test defect. Reason={Reason}",
                    preBuildDecision.Reason);

                return new GeneratedTestExecutionResult
                {
                    GeneratedTestCode = generatedTest,
                    GeneratedTestMethodName = testMethodName,
                    CodeExtracted = true,
                    MethodNameExtracted = true,
                    ApplicationSucceeded = true,
                    AppliedFilePath = actionResult.AppliedFilePath,
                    ActionKind = actionResult.ActionKind,
                    PatchApplicationOutcome = actionResult.PatchApplicationOutcome,
                    AppliedUsingCount = actionResult.AppliedUsingCount,
                    AppliedHelperCount = actionResult.AppliedHelperCount,
                    BaselineCoverage = baseline.Coverage,
                    BaselineMutationScore = baseline.MutationScore,
                    BaselineTestRunId = baseline.TestRunId,
                    CompilationSucceeded = false,
                    RoslynValidationSucceeded = roslynValidation.Succeeded,
                    RoslynValidationSkipped = roslynValidation.Skipped,
                    RoslynDiagnosticsBefore = roslynValidation.Before.Diagnostics,
                    RoslynDiagnosticsAfter = roslynValidation.After.Diagnostics,
                    NewRoslynDiagnostics = roslynValidation.NewDiagnostics,
                    FailureKind = TestFailureKind.Compilation,
                    CompilationErrors = FormatDiagnostics(roslynValidation.NewDiagnostics),
                    ErrorLogs = FormatDiagnostics(roslynValidation.NewDiagnostics),
                    FailureStage = "roslyn-pre-build",
                    FailureCategory = preBuildDecision.FailureClass?.ToString() ?? "roslyn_pre_build_rejected",
                    FailureSummary = preBuildDecision.Reason
                };
            }

            var validationResult = await _buildTestService.ValidateBuildAsync(
                context.TestProjectPath,
                cancellationToken);

            if (!validationResult.IsSuccess)
            {
                return new GeneratedTestExecutionResult
                {
                    GeneratedTestCode = generatedTest,
                    GeneratedTestMethodName = testMethodName,
                    CodeExtracted = true,
                    MethodNameExtracted = true,
                    ApplicationSucceeded = true,
                    AppliedFilePath = actionResult.AppliedFilePath,
                    ActionKind = actionResult.ActionKind,
                    PatchApplicationOutcome = actionResult.PatchApplicationOutcome,
                    AppliedUsingCount = actionResult.AppliedUsingCount,
                    AppliedHelperCount = actionResult.AppliedHelperCount,
                    BaselineCoverage = baseline.Coverage,
                    BaselineMutationScore = baseline.MutationScore,
                    BaselineTestRunId = baseline.TestRunId,
                    CompilationSucceeded = false,
                    RoslynValidationSucceeded = roslynValidation.Succeeded,
                    RoslynValidationSkipped = roslynValidation.Skipped,
                    RoslynDiagnosticsBefore = roslynValidation.Before.Diagnostics,
                    RoslynDiagnosticsAfter = roslynValidation.After.Diagnostics,
                    NewRoslynDiagnostics = roslynValidation.NewDiagnostics,
                    FailureKind = TestFailureKind.Compilation,
                    CompilationErrors = validationResult.LogText,
                    StructuredErrors = validationResult.StructuredErrors,
                    ErrorLogs = validationResult.LogText,
                    FailureStage = "build",
                    FailureCategory = "docker_compilation_validation_failed",
                    FailureSummary = "Docker build validation failed before test execution."
                };
            }

            await RefreshProjectMetadataAsync(context.TestProjectPath, origin, cancellationToken);

            // Resolve the persisted generated-test member (post-analysis) and mark it generated,
            // so its invocations/assertions can be linked back to this execution.
            var generatedTestMemberId = await _memberRepository.ResolveAndMarkGeneratedTestMemberAsync(
                testMethodName, actionResult.AppliedFilePath, origin);

            var assertions = generatedTestMemberId is { } memberId
                ? (await _assertionStrengthRepository.GetForMembersAsync([memberId], cancellationToken))
                .GetValueOrDefault(memberId)
                : null;

            var buildResult = await RunScopedValidationMetricsAsync(
                context,
                experimentRunId,
                isMutationBaseline: false,
                origin);
            var metrics = baselineTestRunId.HasValue
                ? await CompareWithSharedBaselineAsync(context, baselineTestRunId.Value, buildResult, cancellationToken)
                : AttemptMetrics.FromRuns(baseline, buildResult);

            return CreateExecutionResult(
                generatedTest,
                testMethodName,
                actionResult,
                buildResult,
                roslynValidation,
                metrics,
                baseline,
                generatedTestMemberId,
                assertions);
        }
        catch (Exception ex)
        {
            return new GeneratedTestExecutionResult
            {
                GeneratedTestCode = generatedTest,
                GeneratedTestMethodName = testMethodName,
                CodeExtracted = true,
                MethodNameExtracted = true,
                BaselineCoverage = null,
                FailureKind = TestFailureKind.Infrastructure,
                RuntimeErrors = ex.Message,
                ErrorLogs = ex.ToString(),
                FailureStage = "execution",
                FailureCategory = "unexpected_execution_exception",
                FailureSummary = "An unexpected exception occurred while executing the generated test."
            };
        }
    }

    internal static GeneratedTestExecutionResult CreateExecutionResult(
        string generatedTest,
        string testMethodName,
        GeneratedTestApplicationResult actionResult,
        TestRunModel buildResult,
        RoslynGeneratedTestValidationResult roslynValidation,
        AttemptMetrics metrics,
        BaselineMeasurement baseline,
        int? generatedTestMemberId,
        TestAssertions? assertions)
    {
        var compilationSucceeded = DidCompilationSucceed(buildResult);
        var passing = OutcomeRules.Passed(buildResult, baseline.Outcomes);
        var testsExecuted = buildResult.Results.Count > 0;
        var allTestsPassed = compilationSucceeded && passing.Passed;

        var result = new GeneratedTestExecutionResult
        {
            GeneratedTestCode = generatedTest,
            GeneratedTestMethodName = testMethodName,
            CodeExtracted = true,
            MethodNameExtracted = true,
            ApplicationSucceeded = true,
            AppliedFilePath = actionResult.AppliedFilePath,
            ActionKind = actionResult.ActionKind,
            PatchApplicationOutcome = actionResult.PatchApplicationOutcome,
            AppliedUsingCount = actionResult.AppliedUsingCount,
            AppliedHelperCount = actionResult.AppliedHelperCount,
            CompilationSucceeded = compilationSucceeded,
            TestsExecuted = testsExecuted,
            AllTestsPassed = allTestsPassed,
            FailedTestCount = passing.Failed.Count,
            BaselineCoverage = metrics.CoverageBefore,
            CoverageAfter = metrics.CoverageAfter,
            CoverageImprovement = metrics.CoverageDelta,
            BaselineMutationScore = metrics.MutationScoreBefore,
            MutationScoreAfter = metrics.MutationScoreAfter,
            MutationScoreImprovement = metrics.MutationScoreDelta,
            GeneratedTestExecutionTimeMs = ResolveGeneratedTestExecutionTimeMs(
                buildResult.Results,
                testMethodName),
            RoslynValidationSucceeded = roslynValidation.Succeeded,
            RoslynValidationSkipped = roslynValidation.Skipped,
            RoslynDiagnosticsBefore = roslynValidation.Before.Diagnostics,
            RoslynDiagnosticsAfter = roslynValidation.After.Diagnostics,
            NewRoslynDiagnostics = roslynValidation.NewDiagnostics,
            TestRun = buildResult,
            BaselineTestRunId = baseline.TestRunId,
            GeneratedTestMemberId = generatedTestMemberId,
            Assertions = assertions,
            FailureKind = TestFailureKind.None
        };

        if (!compilationSucceeded)
            return result.WithFailure(
                buildResult.FailureAnalysis != null ? MapFailureKind(buildResult.FailureAnalysis) : TestFailureKind.Compilation,
                buildResult.FailureAnalysis?.Evidence,
                null,
                null,
                buildResult.FailureAnalysis?.Stage ?? "build",
                buildResult.FailureAnalysis?.Category ?? "build_failed",
                buildResult.FailureAnalysis?.Summary ?? "Build failed before test execution.");

        // A part of the tests didn't run, and the ones that did can't make up for it.
        if (buildResult.FailureAnalysis != null && passing.Failed.Count == 0)
            return result.WithFailure(
                MapFailureKind(buildResult.FailureAnalysis),
                null,
                buildResult.FailureAnalysis.Evidence,
                null,
                buildResult.FailureAnalysis.Stage,
                buildResult.FailureAnalysis.Category,
                buildResult.FailureAnalysis.Summary);

        if (passing.Failed.Count == 0 && passing.NewlySkipped.Count > 0)
        {
            var names = string.Join(", ", passing.NewlySkipped.Select(x => x.TestName).Distinct());
            var skipped = $"Skipped, and not skipped before the attempt: {names}. Every test has to run.";
            return result.WithFailure(
                TestFailureKind.Runtime, null, skipped, null, "test", "test_skipped", skipped);
        }

        if (!allTestsPassed)
        {
            var errors = passing.Failed.Count == 0
                ? "No test ran."
                : string.Join(Environment.NewLine, passing.Failed.Select(DescribeFailure).Distinct());

            return result.WithFailure(
                TestFailureKind.Runtime,
                null,
                errors,
                errors,
                "test",
                "test_failed",
                $"{passing.Failed.Count} generated test assertion or execution failure(s).");
        }

        return result;
    }

    private static string DescribeFailure(TestResultModel test)
    {
        return string.IsNullOrWhiteSpace(test.ErrorMessage)
            ? $"{test.TestName} ended with the outcome {test.Outcome}, without a message."
            : test.ErrorMessage;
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

    /// <summary>
    /// Compares the attempt with the candidate's shared baseline through the same stored-report
    /// path the agent-tool lane uses, so both lanes report identical before values and deltas.
    /// </summary>
    private async Task<AttemptMetrics> CompareWithSharedBaselineAsync(
        CandidateMethodContext context,
        int baselineTestRunId,
        TestRunModel buildResult,
        CancellationToken cancellationToken)
    {
        var comparison = await _metricComparisonService.CompareAsync(
            context.Method.MemberId,
            baselineTestRunId,
            buildResult.DbId > 0 ? buildResult.DbId : null,
            cancellationToken);
        return new AttemptMetrics(
            comparison.CoverageBefore,
            comparison.CoverageAfter,
            comparison.CoverageDelta,
            comparison.MutationScoreBefore,
            comparison.MutationScoreAfter,
            comparison.MutationScoreDelta);
    }

    /// <param name="Outcomes">How its tests ended. Null when that isn't known.</param>
    internal sealed record BaselineMeasurement(
        int? TestRunId, double? Coverage, double? MutationScore, IReadOnlyList<TestOutcome>? Outcomes);

    internal sealed record AttemptMetrics(
        double? CoverageBefore,
        double? CoverageAfter,
        double? CoverageDelta,
        double? MutationScoreBefore,
        double? MutationScoreAfter,
        double? MutationScoreDelta)
    {
        // Without a shared baseline (generate-tests), both runs are compared in memory.
        public static AttemptMetrics FromRuns(BaselineMeasurement baseline, TestRunModel buildResult)
        {
            var coverageAfter = ResolveScopedMethodCoverage(buildResult);
            return new AttemptMetrics(
                baseline.Coverage,
                coverageAfter,
                coverageAfter.HasValue && baseline.Coverage.HasValue
                    ? coverageAfter.Value - baseline.Coverage.Value
                    : null,
                baseline.MutationScore,
                buildResult.MutationScore,
                baseline.MutationScore.HasValue && buildResult.MutationScore.HasValue
                    ? buildResult.MutationScore.Value - baseline.MutationScore.Value
                    : null);
        }
    }

    private Task<TestRunModel> RunScopedValidationMetricsAsync(
        CandidateMethodContext context,
        int? experimentRunId,
        bool isMutationBaseline,
        MemberAnalysisOrigin? attempt = null)
    {
        return _buildTestService.BuildTestAsync(
            BuildTestRunRequest.CreateIteration(
                context.TestProjectPath,
                context.TargetBuildFramework,
                context.ToTargetMemberDescriptor(),
                string.IsNullOrWhiteSpace(context.SourceProjectPath) ? null : context.SourceProjectPath,
                experimentRunId,
                isMutationBaseline,
                attempt));
    }

    private static double? ResolveScopedMethodCoverage(TestRunModel run)
    {
        return run is GeneratedTestRunModel generatedRun
            ? generatedRun.MethodCoverage
            : null;
    }

    internal static bool IsUsableValidationRun(TestRunModel run)
    {
        return DidCompilationSucceed(run) &&
               run.Results.Count > 0 &&
               run.FailureAnalysis == null;
    }

    private async Task RefreshProjectMetadataAsync(
        string testProjectPath,
        MemberAnalysisOrigin origin,
        CancellationToken cancellationToken)
    {
        var analysisProject = _context.Project.Projects.FirstOrDefault(x =>
            string.Equals(Path.GetFullPath(x.FilePath), Path.GetFullPath(testProjectPath),
                StringComparison.OrdinalIgnoreCase));

        if (analysisProject == null) return;

        // Analyze all projects in topological order with a shared member ID dictionary so
        // that cross-project invocations from the re-analyzed test project can resolve
        // production member IDs. Production projects are upserted idempotently (unchanged
        // content → same DB ID returned) and then the test project is analyzed with its
        // newly-applied generated test, producing correct cross-project Invocation edges.
        var sharedMemberIds = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var project in TopologicallySorted(_context.Project.Projects))
            await _analyzeProjectService.AnalyzeProjectAsync(
                project,
                sharedMemberIds,
                origin);
        await _analyzeProjectService.RefreshSourceTestMappingsAsync(
            sharedMemberIds.Values,
            origin,
            cancellationToken);

        await _codeMetricsService.CollectCodeMetricsAsync(analysisProject, origin, cancellationToken);

        if (_context.Project.DbId != 0)
            await _testSmellService.CollectAsync(testProjectPath, origin, cancellationToken);
    }

    /// <summary>
    /// Returns projects sorted so every dependency comes before the projects that reference
    /// it (dependencies-first topological order). Mirrors <c>AnalyzeProjectStep.TopologicallySorted</c>.
    /// </summary>
    private static IEnumerable<CSharpProjectModel> TopologicallySorted(
        IReadOnlyList<CSharpProjectModel> projects)
    {
        var byPath = projects.ToDictionary(
            p => p.FilePath,
            p => p,
            StringComparer.OrdinalIgnoreCase);

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<CSharpProjectModel>(projects.Count);

        void Visit(CSharpProjectModel project)
        {
            if (!visited.Add(project.FilePath)) return;
            foreach (var refPath in project.ProjectReferences)
                if (byPath.TryGetValue(refPath, out var dependency))
                    Visit(dependency);
            result.Add(project);
        }

        foreach (var project in projects)
            Visit(project);

        return result;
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

    private static bool DidCompilationSucceed(TestRunModel buildResult)
    {
        if (buildResult.Results.Count == 0 && buildResult.Coverage == 0) return false;

        return buildResult.FailureAnalysis?.Stage switch
        {
            "restore" or "build" or "infrastructure" or "unknown" => false,
            _ => true
        };
    }

    [Rule(RuleGroup.Outcome, 2, "failure-kind", "What kind of failure did a model's attempt end in?",
        Steps =
        [
            "`Generation`: the reply held no test, or the test couldn't be put into the test file.",
            "`Compilation`: the [check before the build](#build-check) or the build itself found errors, or the " +
            "stage of the [failed run](#failed-run) is `restore` or `build`.",
            "`Runtime`: a test didn't pass, or the stage is `test` or `coverage`.",
            "`Infrastructure`: the stage is `infrastructure`, the baseline run before the attempt failed, or " +
            "TestMap itself had an error.",
            "`Unknown`: the stage is `unknown`."
        ],
        Notes =
        [
            "A failed assertion is `Runtime` too. TestMap doesn't tell the two apart.",
            "An agent's attempt has no failure kind: `status`, `compiled` and `passed` say how it ended."
        ],
        Recorded = "`attempts`: `failure_kind`, `failure_stage` and `failure_category`")]
    private static TestFailureKind MapFailureKind(FailureAnalysisModel failureAnalysis)
    {
        return failureAnalysis.Stage switch
        {
            "restore" or "build" => TestFailureKind.Compilation,
            "test" or "coverage" => TestFailureKind.Runtime,
            "infrastructure" => TestFailureKind.Infrastructure,
            _ => TestFailureKind.Unknown
        };
    }

    private static string FormatDiagnostics(IReadOnlyList<RoslynDiagnosticSnapshot> diagnostics)
    {
        if (diagnostics.Count == 0) return string.Empty;

        return string.Join(
            Environment.NewLine,
            diagnostics.Select(x =>
                $"{x.Id} {x.Severity} {x.FilePath ?? string.Empty}({x.StartLine + 1},{x.StartColumn + 1}): {x.Message}"));
    }
}

internal static class GeneratedTestExecutionResultExtensions
{
    public static GeneratedTestExecutionResult WithFailure(
        this GeneratedTestExecutionResult result,
        TestFailureKind failureKind,
        string? compilationErrors,
        string? runtimeErrors,
        string? assertionErrors,
        string failureStage,
        string failureCategory,
        string failureSummary)
    {
        return new GeneratedTestExecutionResult
        {
            GeneratedTestCode = result.GeneratedTestCode,
            GeneratedTestMethodName = result.GeneratedTestMethodName,
            CodeExtracted = result.CodeExtracted,
            MethodNameExtracted = result.MethodNameExtracted,
            SyntaxValid = result.SyntaxValid,
            ApplicationSucceeded = result.ApplicationSucceeded,
            AppliedFilePath = result.AppliedFilePath,
            ActionKind = result.ActionKind,
            CompilationSucceeded = result.CompilationSucceeded,
            TestsExecuted = result.TestsExecuted,
            AllTestsPassed = false,
            FailedTestCount = result.FailedTestCount,
            BaselineCoverage = result.BaselineCoverage,
            CoverageAfter = result.CoverageAfter,
            CoverageImprovement = result.CoverageImprovement,
            BaselineMutationScore = result.BaselineMutationScore,
            MutationScoreAfter = result.MutationScoreAfter,
            MutationScoreImprovement = result.MutationScoreImprovement,
            FailureKind = failureKind,
            CompilationErrors = compilationErrors,
            RuntimeErrors = runtimeErrors,
            AssertionErrors = assertionErrors,
            ErrorLogs = runtimeErrors ?? compilationErrors,
            FailureStage = failureStage,
            FailureCategory = failureCategory,
            FailureSummary = failureSummary,
            RoslynValidationSucceeded = result.RoslynValidationSucceeded,
            RoslynValidationSkipped = result.RoslynValidationSkipped,
            RoslynDiagnosticsBefore = result.RoslynDiagnosticsBefore,
            RoslynDiagnosticsAfter = result.RoslynDiagnosticsAfter,
            NewRoslynDiagnostics = result.NewRoslynDiagnostics,
            GeneratedTestExecutionTimeMs = result.GeneratedTestExecutionTimeMs,
            TestRun = result.TestRun,
            BaselineTestRunId = result.BaselineTestRunId,
            GeneratedTestMemberId = result.GeneratedTestMemberId,
            Assertions = result.Assertions,
            ExecutedAt = result.ExecutedAt
        };
    }
}
