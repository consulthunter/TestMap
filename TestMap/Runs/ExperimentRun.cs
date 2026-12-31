using TestMap.Execution;
using TestMap.Execution.Steps;

namespace TestMap.Runs;

/// <summary>
/// Pipeline for running AI provider comparison experiments.
/// Executes: Clone → Load DB → Extract → Insert → Analyze → Build → Map → Run Experiment
/// </summary>
public class ExperimentRun : IPipelineRun
{
    private readonly CloneRepoStep _cloneRepoStep;
    private readonly LoadDatabaseStep _loadDatabaseStep;
    private readonly ExtractInfoStep _extractInfoStep;
    private readonly FindCollectedDatabaseStep _findCollectedDatabaseStep;
    private readonly InsertProjectInfoStep _insertProjectInfoStep;
    private readonly AnalyzeProjectStep _analyzeProjectStep;
    private readonly CollectCodeMetricsStep _collectCodeMetricsStep;
    private readonly CollectTestSmellsStep _collectTestSmellsStep;
    private readonly BuildTestForExperimentStep _buildTestStep;
    private readonly KeepCollectedDatabaseStep _keepCollectedDatabaseStep;
    private readonly WriteCollectTestsResultStep _writeCollectTestsResultStep;
    private readonly RunExperimentStep _runExperimentStep;

    public ExperimentRun(
        CloneRepoStep cloneRepoStep,
        LoadDatabaseStep loadDatabaseStep,
        ExtractInfoStep extractInfoStep,
        FindCollectedDatabaseStep findCollectedDatabaseStep,
        InsertProjectInfoStep insertProjectInfoStep,
        AnalyzeProjectStep analyzeProjectStep,
        CollectCodeMetricsStep collectCodeMetricsStep,
        CollectTestSmellsStep collectTestSmellsStep,
        BuildTestForExperimentStep buildTestStep,
        KeepCollectedDatabaseStep keepCollectedDatabaseStep,
        WriteCollectTestsResultStep writeCollectTestsResultStep,
        RunExperimentStep runExperimentStep)
    {
        _cloneRepoStep = cloneRepoStep;
        _loadDatabaseStep = loadDatabaseStep;
        _extractInfoStep = extractInfoStep;
        _findCollectedDatabaseStep = findCollectedDatabaseStep;
        _insertProjectInfoStep = insertProjectInfoStep;
        _analyzeProjectStep = analyzeProjectStep;
        _collectCodeMetricsStep = collectCodeMetricsStep;
        _collectTestSmellsStep = collectTestSmellsStep;
        _buildTestStep = buildTestStep;
        _keepCollectedDatabaseStep = keepCollectedDatabaseStep;
        _writeCollectTestsResultStep = writeCollectTestsResultStep;
        _runExperimentStep = runExperimentStep;
    }

    public RunPipeline CreatePipeline()
    {
        return new RunPipeline([
            _cloneRepoStep,
            _loadDatabaseStep,
            _extractInfoStep,
            _findCollectedDatabaseStep,
            _insertProjectInfoStep,
            _analyzeProjectStep,
            _collectCodeMetricsStep,
            _collectTestSmellsStep,
            _buildTestStep,
            _keepCollectedDatabaseStep,
            _writeCollectTestsResultStep,
            _runExperimentStep
        ]);
    }
}
