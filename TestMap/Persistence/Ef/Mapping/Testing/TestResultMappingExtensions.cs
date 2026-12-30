using TestMap.Models.Results;
using TestMap.Persistence.Ef.Entities.Testing;

namespace TestMap.Persistence.Ef.Mappings;

public static class TestResultMappingExtensions
{
    public static TestResultEntity ToEntity(this TestResultModel model, int testRunId)
    {
        return new TestResultEntity
        {
            TestRunId = testRunId,
            RunId = model.RunId,
            RunDate = model.RunDate,
            MethodId = model.MethodId,
            TestName = model.TestName,
            Outcome = model.Outcome,
            Duration = model.Duration,
            ErrorMessage = model.ErrorMessage
        };
    }
}