using TestMap.Models.Generation;

namespace TestMap.Experiments.Bootstrap;

public interface ITestBootstrapDetectionService
{
    Task<TestBootstrapDetectionResult> DetectAsync(CancellationToken cancellationToken = default);
}