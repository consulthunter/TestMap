using TestMap.Execution;
using TestMap.Execution.Steps;

namespace TestMap.Runs;

public class CollectTestsRun : IPipelineRun
{
    private readonly CloneRepoStep _cloneRepoStep;
    private readonly LoadDatabaseStep _loadDatabaseStep;
    private readonly ExtractInfoStep _extractInfoStep;
    private readonly InsertProjectInfoStep _insertProjectInfoStep;
    private readonly AnalyzeProjectStep _analyzeProjectStep;
    private readonly CollectCodeMetricsStep _collectCodeMetricsStep;
    private readonly CollectTestSmellsStep _collectTestSmellsStep;
    private readonly BuildTestInOwnImageStep _buildTestStep;
    private readonly WriteCollectTestsResultStep _writeCollectTestsResultStep;

    public CollectTestsRun(
        CloneRepoStep cloneRepoStep,
        LoadDatabaseStep loadDatabaseStep,
        ExtractInfoStep extractInfoStep,
        InsertProjectInfoStep insertProjectInfoStep,
        AnalyzeProjectStep analyzeProjectStep,
        CollectCodeMetricsStep collectCodeMetricsStep,
        CollectTestSmellsStep collectTestSmellsStep,
        BuildTestInOwnImageStep buildTestStep,
        WriteCollectTestsResultStep writeCollectTestsResultStep
    )
    {
        _cloneRepoStep = cloneRepoStep;
        _loadDatabaseStep = loadDatabaseStep;
        _extractInfoStep = extractInfoStep;
        _insertProjectInfoStep = insertProjectInfoStep;
        _analyzeProjectStep = analyzeProjectStep;
        _collectCodeMetricsStep = collectCodeMetricsStep;
        _collectTestSmellsStep = collectTestSmellsStep;
        _buildTestStep = buildTestStep;
        _writeCollectTestsResultStep = writeCollectTestsResultStep;
    }

    public RunPipeline CreatePipeline()
    {
        return new RunPipeline([
            _cloneRepoStep,
            _loadDatabaseStep,
            _extractInfoStep,
            _insertProjectInfoStep,
            _analyzeProjectStep,
            _collectCodeMetricsStep,
            _collectTestSmellsStep,
            _buildTestStep,
            _writeCollectTestsResultStep
        ]);
    }
}
