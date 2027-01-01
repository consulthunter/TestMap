using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TestMap.App;
using TestMap.Execution.Steps;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Paths;
using TestMap.Persistence.Ef.Repositories;
using TestMap.Persistence.Ef.Repositories.Code;
using TestMap.Persistence.Ef.Repositories.Coverage;
using TestMap.Persistence.Ef.Repositories.AgentTools;
using TestMap.Persistence.Ef.Repositories.Experiment;
using TestMap.Persistence.Ef.Repositories.MutationTesting;
using TestMap.Persistence.Ef.Repositories.Testing;
using TestMap.Runs;
using TestMap.Services.ProjectDiscovery;
using TestMap.Services.Configuration;
using TestMap.Services.TestExecution.Mapping;
using TestMap.Services.RepoOperations;
using TestMap.Services.StaticAnalysis;
using TestMap.Services.StaticAnalysis.Assertions;
using TestMap.Services.StaticAnalysis.Enrichment;
using TestMap.Services.TestExecution;
using TestMap.Services.TestExecution.Images;
using TestMap.Services.TestExecution.Machine;
using TestMap.Services.TestExecution.Collection;
using TestMap.Services.TestGeneration;
using TestMap.Services.Tasks;
using TestMap.Services.TestGeneration.Bootstrap;
using TestMap.Services.TestGeneration.Context;
using TestMap.Services.TestGeneration.Providers;
using TestMap.Services.TestGeneration.Providers.Abstractions;
using TestMap.Services.TestGeneration.Providers.Amazon;
using TestMap.Services.TestGeneration.Providers.Anthropic;
using TestMap.Services.TestGeneration.Providers.Custom;
using TestMap.Services.TestGeneration.Providers.Google;
using TestMap.Services.TestGeneration.Providers.Ollama;
using TestMap.Services.TestGeneration.Providers.OpenAI;
using TestMap.Services.TestGeneration.Editing;
using TestMap.Services.TestGeneration.Execution;
using TestMap.Services.TestGeneration.Strategies;
using TestMap.Services.TestGeneration.Workspace;
using TestMap.Services.AgentTools;
using TestMap.Services.Experiment.Evaluation;
using TestMap.Services.Experiment.Execution;
using TestMap.Services.Experiment.Reporting;
using TestMap.Services.Experiment.TaskCards;
using TestMap.Services.TestGeneration.TargetSelection;
using TestMap.Services.TestGeneration.TargetSelection.Strategies;
using TestMap.Services.TestGeneration.Validation;
using TestMap.Services.Targets;
using TestMap.Services.Targets.Contracts;
using TestMap.Services.Logging;

namespace TestMap.Services;

/// <summary>
/// Extension methods for configuring TestMap services in the dependency injection container.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Adds core TestMap services including test building, generation, and collection services.
    /// </summary>
    public static IServiceCollection AddTestMapCore(this IServiceCollection services)
    {
        services.AddScoped<BuildTestService>();
        services.AddScoped<IBuildTestService>(sp => sp.GetRequiredService<BuildTestService>());
        services.AddScoped<CallFailureService>();
        services.AddScoped<ProjectArtifactCleanupService>();
        services.AddScoped<DockerRuntimePathMapper>();
        services.AddScoped<DockerCommandRunner>();
        services.AddScoped<IDockerCli>(sp => sp.GetRequiredService<DockerCommandRunner>());
        services.AddScoped<RepositoryImageService>();
        services.AddScoped<CollectedResultsStore>();
        services.AddScoped<CollectedDatabaseService>();
        services.AddScoped<BuildTestResultCollector>();
        services.AddScoped<TestGenerator>();
        services.AddScoped<ITestBootstrapDetectionService, TestBootstrapDetectionService>();
        services.AddScoped<ITestProjectBootstrapService, TestProjectBootstrapService>();
        services.AddScoped<ITestProjectScaffoldingService, TestProjectScaffoldingService>();
        services.AddScoped<ITestTypeClassificationService, TestTypeClassificationService>();
        services.AddScoped<ITestBootstrapService, TestBootstrapService>();
        services.AddScoped<IGeneratedTestExecutionService, GeneratedTestExecutionService>();
        services.AddScoped<IGenerationValidationService, GenerationValidationService>();
        services.AddScoped<IRoslynGeneratedTestValidationService, RoslynGeneratedTestValidationService>();
        services.AddSingleton(TaskCatalog.BuiltIn);
        services.AddSingleton(MachineGate.Shared);
        services.AddScoped<MachineService>();
        services.AddScoped<ITestGenerationPipelineService, TestGenerationPipelineService>();
        services.AddScoped<ITestGenerationApproach, NaiveGenerationApproach>();
        services.AddScoped<ITestGenerationApproach, MetricsDrivenGenerationApproach>();
        services.AddScoped<ITestGenerationApproach, ActionAwareGenerationApproach>();
        services.AddScoped<ITestCodeEditService, TestCodeEditService>();
        services.AddScoped<IBasicExtensionPatchApplicationService, BasicExtensionPatchApplicationService>();
        services.AddScoped<ITestActionExecutor, BasicExtensionTestActionExecutor>();
        services.AddScoped<ITestActionExecutor, ActionAwareTestActionExecutor>();
        services.AddScoped<IGeneratedTestApplicationService, GeneratedTestApplicationService>();
        services.AddScoped<RollbackWorkspaceService>();
        services.AddScoped<IWorkspaceIntegrityService, WorkspaceIntegrityService>();
        services.AddScoped<IGenerationWorkspaceService, GenerationWorkspaceService>();
        services.AddScoped<CollectCoverageResultsService>();
        services.AddScoped<CollectMutationTestingResultsService>();
        services.AddScoped<CollectTestResultsService>();
        services.AddScoped<FoundTestsCheck>();
        services.AddScoped<CollectTestsResultWriter>();
        services.AddScoped<MapCoverageService>();
        services.AddScoped<MapMutationService>();
        services.AddScoped<TestLinkCheckService>();
        services.AddAgentToolServices();

        return services;
    }

    /// <summary>
    /// Adds agent tool evaluation services.
    /// Note: IAgentToolRunner is NOT registered globally. Production call sites choose the
    /// Docker runner explicitly, while tests can provide local test doubles.
    /// </summary>
    public static IServiceCollection AddAgentToolServices(this IServiceCollection services)
    {
        services.AddScoped<IAgentToolEnvironmentResolver, AgentToolEnvironmentResolver>();
        services.AddScoped<DockerToolRunner>();
        services.AddScoped<ToolAttemptRepository>();
        services.AddScoped<TaskCardWriter>();

        return services;
    }

    /// <summary>
    /// Adds AI generation providers for test generation.
    /// </summary>
    public static IServiceCollection AddAiProviders(this IServiceCollection services)
    {
        services.AddScoped<IAiGenerationProvider, OpenAiGenerationProvider>();
        services.AddScoped<IAiGenerationProvider, CustomOpenAiGenerationProvider>();
        services.AddScoped<IAiGenerationProvider, OllamaGenerationProvider>();
        services.AddScoped<IAiGenerationProvider, GoogleGeminiGenerationProvider>();
        services.AddScoped<IAiGenerationProvider, GoogleCloudGenerationProvider>();
        services.AddScoped<IAiGenerationProvider, AmazonGenerationProvider>();
        services.AddScoped<IAiGenerationProvider, AnthropicGenerationProvider>();

        return services;
    }

    /// <summary>
    /// Adds repository operations and project analysis services.
    /// </summary>
    public static IServiceCollection AddProjectServices(this IServiceCollection services)
    {
        services.AddScoped<ProjectLogDirectoryAllocator>();
        services.AddScoped<TargetIdentityService>();
        services.AddScoped<TargetFingerprintService>();
        services.AddScoped<IAtomicFilePublisher, AtomicFilePublisher>();
        services.AddScoped<ITargetImportService, DelimitedTargetImportService>();
        services.AddScoped<ITargetManifestSerializer, TargetManifestSerializer>();
        services.AddScoped<TargetRejectionReportWriter>();
        services.AddScoped<TargetManifestCreationService>();
        services.AddScoped<ISingleRepositoryUrlParser, SingleRepositoryUrlParser>();
        services.AddScoped<SingleRepositoryResolutionSanitizer>();
        services.AddScoped<SingleRepositoryResolutionValidator>();
        services.AddScoped<ISingleRepositoryResolutionSerializer, SingleRepositoryResolutionSerializer>();
        services.AddScoped<GitHubRepositoryResolutionFailureClassifier>();
        services.AddScoped<IRepositoryResolutionClient>(sp => new GitHubRepositoryResolutionClient(
            Environment.GetEnvironmentVariable("GITHUB_TOKEN"),
            sp.GetRequiredService<GitHubRepositoryResolutionFailureClassifier>()));
        services.AddScoped<ISingleRepositoryResolver, SingleRepositoryResolver>();
        services.AddScoped<SingleRepositoryTargetContractValidator>();
        services.AddScoped<SingleRepositoryTargetPathResolver>();
        services.AddScoped<SingleRepositoryTargetCreationService>();
        services.AddScoped<IRemoteRepositoryProbe, LibGitRemoteRepositoryProbe>();
        services.AddScoped<ITargetVerificationService, TargetVerificationService>();
        services.AddScoped<TargetVerificationCoordinator>();
        services.AddScoped<TargetVerificationReportWriter>();
        services.AddScoped<TargetExecutionReportWriter>();
        services.AddScoped<TargetPathResolver>();
        services.AddScoped<ITargetSourceReader, TargetSourceReader>();
        services.AddScoped<RepositoryUrlService>();
        services.AddScoped<IRevisionWorkspaceLock>(provider =>
            new RevisionWorkspaceLock(CommandOf(provider.GetRequiredService<IConfigurationService>().RunMode)));
        services.AddScoped<ICheckoutHold, CheckoutHold>();
        services.AddScoped<IRepositoryMaterializationService, RepositoryMaterializationService>();
        services.AddScoped<IRepoOperations, RepoOperations.RepoOperations>();
        services.AddScoped<IStaticAnalysisWorkspace, StaticAnalysisWorkspace>();
        services.AddScoped<IRoslynSourceTestTraceService, RoslynSourceTestTraceService>();
        services.AddScoped<IAnalyzeProjectService, AnalyzeProjectService>();
        services.AddScoped<ICodeMetricsService, CodeMetricsService>();
        services.AddScoped<ITestSmellService, TestSmellService>();
        services.AddScoped<XNoseNextService>();
        services.AddScoped<IProjectBuildAnalysisService, ProjectBuildAnalysisService>();
        services.AddScoped<IExtractInformationService, ExtractInformationService>();
        services.AddScoped<IGenerateTestService, GenerateTestService>();
        services.AddScoped<ICloneRepoService, CloneRepoService>();
        services.AddScoped<IDeleteProjectService, DeleteProjectService>();

        return services;
    }

    /// <summary>
    /// Adds all TestMap repositories for data access.
    /// </summary>
    public static IServiceCollection AddTestMapRepositories(this IServiceCollection services)
    {
        services.AddScoped<ProjectRepository>();
        services.AddScoped<CSharpSolutionRepository>();
        services.AddScoped<CSharpProjectRepository>();
        services.AddScoped<ProjectStructureRepository>();
        services.AddScoped<FileRepository>();
        services.AddScoped<ObjectRepository>();
        services.AddScoped<MemberRepository>();
        services.AddScoped<InvocationRepository>();
        services.AddScoped<CodeMetricRepository>();
        services.AddScoped<CoverageReportRepository>();
        services.AddScoped<ObjectCoverageRepository>();
        services.AddScoped<MemberCoverageRepository>();
        services.AddScoped<MutationTestingReportRepository>();
        services.AddScoped<TestRunRepository>();
        services.AddScoped<TestResultRepository>();
        services.AddScoped<TestSmellRepository>();
        services.AddScoped<TestAssertionStrengthRepository>();
        services.AddScoped<EnvironmentRecordRepository>();

        return services;
    }

    /// <summary>
    /// Adds experiment repositories for AI provider comparison experiments.
    /// </summary>
    public static IServiceCollection AddExperimentRepositories(this IServiceCollection services)
    {
        services.AddScoped<ExperimentRunRepository>();
        services.AddScoped<ExperimentMatrixWorkItemRepository>();
        services.AddScoped<CandidateInventoryRepository>();
        services.AddScoped<SourceTestMappingRefreshService>();
        services.AddScoped<CandidateMethodRepository>();
        services.AddScoped<GenerationAttemptRepository>();
        services.AddScoped<ICandidateBaselineStore, CandidateBaselineRepository>();
        services.AddScoped<ISourceTestMappingRefreshService>(sp =>
            sp.GetRequiredService<SourceTestMappingRefreshService>());

        return services;
    }

    /// <summary>
    /// Adds experiment services for AI provider comparison experiments.
    /// </summary>
    public static IServiceCollection AddExperimentServices(this IServiceCollection services)
    {
        services.AddScoped<ICandidateSelectionStrategy, ExistingCandidateSelectionStrategy>();
        services.AddScoped<ICandidateSelectionStrategy, MetricDrivenCandidateSelectionStrategy>();
        services.AddScoped<CandidateMethodSelector>();
        services.AddScoped<IConstructorSignatureService, ConstructorSignatureService>();
        services.AddScoped<IMethodSelectionService, MethodSelectionService>();
        services.AddScoped<CandidateListService>();
        services.AddScoped<IExperimentOrchestrationService, ExperimentOrchestrationService>();
        services.AddScoped<IExperimentResultsWriter, ExperimentResultsWriter>();
        services.AddScoped<IStepAblationVariantGenerator, StepAblationVariantGenerator>();
        services.AddScoped<IGenerationExperimentMatrixGenerator, GenerationExperimentMatrixGenerator>();
        services.AddScoped<IGenerationBudgetExecutor, GenerationBudgetExecutor>();
        services.AddScoped<IExperimentResumeService, ExperimentResumeService>();
        services.AddScoped<ITargetedBaselineService, TargetedBaselineService>();
        services.AddScoped<IAttemptMetricComparisonService, AttemptMetricComparisonService>();
        services.AddScoped<IToolPostAttemptAnalysisService, ToolPostAttemptAnalysisService>();
        services.AddScoped<IToolAttemptGeneratedTestService, ToolAttemptGeneratedTestService>();
        services.AddScoped<IToolPostAttemptMeasurementService, ToolPostAttemptMeasurementService>();

        return services;
    }

    /// <summary>
    /// Adds all pipeline steps for workflow execution.
    /// </summary>
    public static IServiceCollection AddPipelineSteps(this IServiceCollection services)
    {
        services.AddScoped<CloneRepoStep>();
        services.AddScoped<LoadDatabaseStep>();
        services.AddScoped<StartNewCollectionStep>();
        services.AddScoped<FindCollectedDatabaseStep>();
        services.AddScoped<KeepCollectedDatabaseStep>();
        services.AddScoped<ExtractInfoStep>();
        services.AddScoped<InsertProjectInfoStep>();
        services.AddScoped<AnalyzeProjectStep>();
        services.AddScoped<CollectCodeMetricsStep>();
        services.AddScoped<CollectTestSmellsStep>();
        services.AddScoped<BuildTestForGenerationStep>();
        services.AddScoped<BuildTestInOwnImageStep>();
        services.AddScoped<BuildTestForExperimentStep>();
        services.AddScoped<WriteCollectTestsResultStep>();
        services.AddScoped<GenerateTestsStep>();
        services.AddScoped<RunExperimentStep>();

        return services;
    }

    /// <summary>
    /// Adds all pipeline run implementations.
    /// </summary>
    public static IServiceCollection AddPipelineRuns(this IServiceCollection services)
    {
        services.AddTransient<CollectTestsRun>();
        services.AddTransient<GenerateTestsRun>();
        services.AddTransient<ExperimentRun>();
        services.AddTransient<StaticAnalysisRun>();

        return services;
    }

    /// <summary>
    /// Adds the pipeline run factory for creating pipeline runs based on run mode.
    /// </summary>
    public static IServiceCollection AddPipelineFactory(this IServiceCollection services)
    {
        services.AddTransient<IPipelineRunFactory, PipelineRunFactory>();

        return services;
    }

    /// <summary>
    /// Adds the TestMap database context with SQLite configuration.
    /// </summary>
    public static IServiceCollection AddTestMapDatabase(
        this IServiceCollection services,
        ProjectContext context)
    {
        services.AddSingleton(new RepositoryPaths(context.Project.DirectoryPath));
        services.AddDbContext<TestMapDbContext>((sp, options) =>
        {
            var dbPath = context.Project.DatabasePath;
            options.UseSqlite($"Data Source={dbPath}");
        });

        return services;
    }

    private static string CommandOf(Models.Configuration.RunMode mode)
    {
        return mode switch
        {
            Models.Configuration.RunMode.CollectTests => "collect-tests",
            Models.Configuration.RunMode.GenerateTests => "generate-tests",
            Models.Configuration.RunMode.Experiment => "experiment",
            _ => "TestMap"
        };
    }

    /// <summary>
    /// Adds all TestMap services needed for project pipeline execution.
    /// This is a convenience method that registers all required services in one call.
    /// </summary>
    public static IServiceCollection AddTestMapServices(
        this IServiceCollection services,
        IConfigurationService configurationService,
        Models.Configuration.TestMapConfig config,
        ProjectContext context)
    {
        // Add singletons
        services.AddSingleton(configurationService);
        services.AddSingleton(config);
        services.AddSingleton(config.RuntimeConfig);
        services.AddScoped<ProjectContext>(_ => context);
        services.AddScoped<TestMapDatabaseInitializer>();

        // Add database
        services.AddTestMapDatabase(context);

        // Add all service groups
        services.AddTestMapCore();
        services.AddAiProviders();
        services.AddProjectServices();

        services.AddTestMapRepositories();
        services.AddExperimentRepositories();
        services.AddExperimentServices();
        services.AddPipelineSteps();
        services.AddPipelineRuns();
        services.AddPipelineFactory();

        return services;
    }
}
