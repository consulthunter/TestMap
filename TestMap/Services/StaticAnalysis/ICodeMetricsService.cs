using TestMap.Models.Code;

namespace TestMap.Services.StaticAnalysis;

public interface ICodeMetricsService
{
    /// <param name="origin">Who the metrics are for. Of an attempt, only the types and members that it added or changed get any.</param>
    Task CollectCodeMetricsAsync(CSharpSolutionModel analysisSolution, MemberAnalysisOrigin? origin = null,
        CancellationToken cancellationToken = default);
    Task CollectCodeMetricsAsync(CSharpProjectModel analysisProject, MemberAnalysisOrigin? origin = null,
        CancellationToken cancellationToken = default);
}