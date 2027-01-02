using TestMap.Models.Generation;

namespace TestMap.Experiments.Bootstrap;

public interface ITestTypeClassificationService
{
    Task<TestTypeClassificationResult> ClassifyAsync(
        string sourceMemberName,
        string sourceCode,
        CancellationToken cancellationToken = default);
}