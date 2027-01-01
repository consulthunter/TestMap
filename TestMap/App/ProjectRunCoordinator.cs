using System.Globalization;
using Microsoft.Build.Locator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using TestMap.Execution;
using TestMap.Experiments.Reporting;
using TestMap.Experiments.Tasks;
using TestMap.Models;
using TestMap.Models.Configuration;
using TestMap.Models.Targets;
using TestMap.Persistence.Ef;
using TestMap.Runs;
using TestMap.Services.Configuration;
using TestMap.Services.RepoOperations;
using TestMap.Services.Targets;

namespace TestMap.App;

public class ProjectRunCoordinator
{
    private readonly List<ProjectModel> _projects;
    private readonly TestMapConfig _config;
    private readonly ILogger _logger;
    private readonly int _maxConcurrency;
    private readonly RunMode _runMode;
    private IConfigurationService ConfigurationService { get; }

    public ProjectRunCoordinator(IConfigurationService configurationService)
    {
        ConfigurationService = configurationService;

        MSBuildLocator.RegisterDefaults();
        TaskCatalog.BuiltIn.Validate(configurationService.Config, configurationService.RunMode);
        configurationService.ConfigureRunAsync().GetAwaiter().GetResult();

        _config = configurationService.Config;
        _projects = configurationService.ProjectModels;
        _maxConcurrency = _config.RuntimeConfig.MaxConcurrency;
        _runMode = configurationService.RunMode;

        var logPath = Path.Combine(
            _config.RuntimeConfig.FilePaths.LogsDirPath ?? string.Empty,
            configurationService.RunStartedAtUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            $"{_runMode}_{configurationService.RunStartedAtUtc:HH-mm-ss}.log");

        _logger = new LoggerConfiguration()
            .Enrich.FromLogContext()
            .WriteTo.File(logPath)
            .CreateLogger();
    }

    public async Task RunAsync()
    {
        _logger.Information("Starting pipeline runner for {ProjectCount} projects", _projects.Count);
        if (_projects.Count == 0)
        {
            _logger.Error("No projects were loaded from the configured target source");
            (_logger as IDisposable)?.Dispose();
            throw new InvalidOperationException("No projects were loaded from the configured target source.");
        }

        // An experiment adds its repositories to the report, and only collect-tests starts a new one.
        await using var report = _runMode is RunMode.CollectTests or RunMode.Experiment
            ? await CollectTestsResultWriter.InitializeReportAsync(
                _config, new ProjectContext(_projects[0]), _runMode == RunMode.CollectTests)
            : null;

        FileStream? reportInUse = null;
        TargetExecutionReportWriter? executionReport = null;
        if (ConfigurationService.TargetManifest is not null &&
            ConfigurationService.TargetManifestSha256 is not null &&
            ConfigurationService.TargetExecutionReportPath is not null)
        {
            executionReport = new TargetExecutionReportWriter(new AtomicFilePublisher());
            // Another run with the same targets keeps its report, and this one gets another name.
            var reportPath = ConfigurationService.TargetExecutionReportPath;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
            reportInUse = SharedFile.TryHold(reportPath + ".in-use");
            if (reportInUse == null)
                reportPath = Path.ChangeExtension(
                    reportPath,
                    string.Create(CultureInfo.InvariantCulture, $"{ConfigurationService.RunStartedAtUtc:HH-mm-ss}-{Environment.ProcessId}.csv"));
            await executionReport.InitializeAsync(
                reportPath,
                ConfigurationService.TargetManifest,
                ConfigurationService.TargetManifestSha256);
        }

        using var semaphore = new SemaphoreSlim(_maxConcurrency);

        var tasks = _projects.Select(async project =>
        {
            await semaphore.WaitAsync();
            try
            {
                try
                {
                    return await RunProjectAsync(project, executionReport);
                }
                catch (Exception exception) when (project.RepositoryTarget is not null && executionReport is not null)
                {
                    await executionReport.UpdateAsync(
                        project.RepositoryTarget.TargetId,
                        TargetExecutionStatus.PipelineFailed,
                        project.MaterializedRevision?.ResolvedCommit,
                        "Target failed before or outside pipeline execution.",
                        "coordinator",
                        exception.GetType().Name,
                        CancellationToken.None);
                    throw;
                }
            }
            finally
            {
                semaphore.Release();
            }
        });

        try
        {
            var failures = (await Task.WhenAll(tasks)).OfType<string>().ToList();
            if (failures.Count > 0)
                throw new InvalidOperationException(
                    $"{failures.Count} of {_projects.Count} project pipelines failed. See the target execution report and project logs for details." +
                    string.Concat(failures.Select(failure => $"{Environment.NewLine}- {failure}")));
            _logger.Information("Pipeline runner finished processing {ProjectCount} projects", _projects.Count);
        }
        catch (Exception exception)
        {
            _logger.Error(exception, "Pipeline runner failed while processing {ProjectCount} projects", _projects.Count);
            throw;
        }
        finally
        {
            reportInUse?.Dispose();
            (_logger as IDisposable)?.Dispose();
        }
    }

    /// <returns>Why the repository failed, or null when it did not.</returns>
    private async Task<string?> RunProjectAsync(ProjectModel project, TargetExecutionReportWriter? executionReport)
    {
        project.EnsureProjectLogDir();

        var context = new ProjectContext(project);
        using var provider = BuildProjectServiceProvider(context);
        var workspacePrepared = false;
        IAsyncDisposable? checkout = null;

        try
        {
            checkout = await provider.GetRequiredService<ICheckoutHold>().HoldAsync();
            if (project.RepositoryTarget is not null)
            {
                await provider.GetRequiredService<IRepoOperations>().PrepareRepositoryAsync();
                workspacePrepared = true;
                await executionReport!.UpdateAsync(
                    project.RepositoryTarget.TargetId,
                    TargetExecutionStatus.Materialized,
                    context.VerifiedBaseCommit,
                    "Target revision was materialized and verified.");
            }

            project.EnsureProjectOutputDir();
            Directory.CreateDirectory(Path.GetDirectoryName(project.DatabasePath!)!);

            using (var scope = provider.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TestMapDbContext>();
                var databaseInitializer = scope.ServiceProvider.GetRequiredService<TestMapDatabaseInitializer>();
                await databaseInitializer.InitializeAsync(db);
            }

            var runFactory = provider.GetRequiredService<IPipelineRunFactory>();
            var run = runFactory.Create(_runMode);

            var pipeline = run.CreatePipeline();
            var projectPipeline = new ProjectPipelineExecutor(context, pipeline);

            if (project.RepositoryTarget is null) workspacePrepared = true;
            await projectPipeline.RunAsync();
            if (project.RepositoryTarget is not null)
                await executionReport!.UpdateAsync(
                    project.RepositoryTarget.TargetId,
                    TargetExecutionStatus.Completed,
                    context.VerifiedBaseCommit,
                    "Target pipeline completed.");
            return null;
        }
        catch (RepositoryMaterializationException exception) when (project.RepositoryTarget is not null)
        {
            var status = exception.Status switch
            {
                MaterializationStatus.WorkspaceBusy => TargetExecutionStatus.WorkspaceBusy,
                MaterializationStatus.AuthenticationFailed => TargetExecutionStatus.AuthenticationFailed,
                MaterializationStatus.RepositoryUnavailable => TargetExecutionStatus.RepositoryUnavailable,
                MaterializationStatus.CommitUnavailable => TargetExecutionStatus.CommitUnavailable,
                _ => TargetExecutionStatus.MaterializationFailed
            };
            await executionReport!.UpdateAsync(
                project.RepositoryTarget.TargetId, status, null, "Target materialization failed.",
                "materialization", exception.Status.ToString());
            var reason = exception.Status == MaterializationStatus.WorkspaceBusy
                ? exception.Message
                : exception.InnerException?.Message ?? exception.Message;
            // The status alone does not say why: log the underlying git/IO failure as well.
            project.Logger?.Error(
                exception.InnerException ?? exception,
                "Pinned target materialization failed with status {Status}: {Reason}",
                exception.Status,
                reason);
            return $"{project.Owner}/{project.RepoName}: {reason}";
        }
        catch (Exception exception) when (project.RepositoryTarget is not null)
        {
            await executionReport!.UpdateAsync(
                project.RepositoryTarget.TargetId, TargetExecutionStatus.PipelineFailed,
                context.VerifiedBaseCommit, "Target pipeline failed.", "pipeline", exception.GetType().Name);
            project.Logger?.Error("Pinned target pipeline failed: {FailureKind}.", exception.GetType().Name);
            return $"{project.Owner}/{project.RepoName}: the pipeline failed ({exception.GetType().Name}).";
        }
        finally
        {
            try
            {
                if (_runMode == RunMode.CollectTests && workspacePrepared)
                    await provider.GetRequiredService<IRepoOperations>().DeleteRepoAsync();
            }
            finally
            {
                if (checkout is not null) await checkout.DisposeAsync();
            }
        }
    }

    private ServiceProvider BuildProjectServiceProvider(ProjectContext context)
    {
        var services = new ServiceCollection();
        services.AddTestMapServices(ConfigurationService, _config, context);
        return services.BuildServiceProvider();
    }
}
