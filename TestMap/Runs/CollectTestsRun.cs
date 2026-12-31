using TestMap.Execution;
using TestMap.Execution.Steps;

namespace TestMap.Runs;

public class CollectTestsRun : IPipelineRun
{
    private readonly CloneRepoStep _cloneRepoStep;
    private readonly LoadDatabaseStep _loadDatabaseStep;
    private readonly StartNewCollectionStep _startNewCollectionStep;
    private readonly ExtractInfoStep _extractInfoStep;
    private readonly InsertProjectInfoStep _insertProjectInfoStep;
    private readonly AnalyzeProjectStep _analyzeProjectStep;
    private readonly CollectCodeMetricsStep _collectCodeMetricsStep;
    private readonly CollectTestSmellsStep _collectTestSmellsStep;
    private readonly BuildTestInOwnImageStep _buildTestStep;
    private readonly KeepCollectedDatabaseStep _keepCollectedDatabaseStep;
    private readonly WriteCollectTestsResultStep _writeCollectTestsResultStep;

    public CollectTestsRun(
        CloneRepoStep cloneRepoStep,
        LoadDatabaseStep loadDatabaseStep,
        StartNewCollectionStep startNewCollectionStep,
        ExtractInfoStep extractInfoStep,
        InsertProjectInfoStep insertProjectInfoStep,
        AnalyzeProjectStep analyzeProjectStep,
        CollectCodeMetricsStep collectCodeMetricsStep,
        CollectTestSmellsStep collectTestSmellsStep,
        BuildTestInOwnImageStep buildTestStep,
        KeepCollectedDatabaseStep keepCollectedDatabaseStep,
        WriteCollectTestsResultStep writeCollectTestsResultStep
    )
    {
        _cloneRepoStep = cloneRepoStep;
        _loadDatabaseStep = loadDatabaseStep;
        _startNewCollectionStep = startNewCollectionStep;
        _extractInfoStep = extractInfoStep;
        _insertProjectInfoStep = insertProjectInfoStep;
        _analyzeProjectStep = analyzeProjectStep;
        _collectCodeMetricsStep = collectCodeMetricsStep;
        _collectTestSmellsStep = collectTestSmellsStep;
        _buildTestStep = buildTestStep;
        _keepCollectedDatabaseStep = keepCollectedDatabaseStep;
        _writeCollectTestsResultStep = writeCollectTestsResultStep;
    }

    public RunPipeline CreatePipeline()
    {
        return new RunPipeline([
            _cloneRepoStep,
            _loadDatabaseStep,
            _startNewCollectionStep,
            _extractInfoStep,
            _insertProjectInfoStep,
            _analyzeProjectStep,
            _collectCodeMetricsStep,
            _collectTestSmellsStep,
            _buildTestStep,
            _keepCollectedDatabaseStep,
            _writeCollectTestsResultStep
        ]);
    }
}
