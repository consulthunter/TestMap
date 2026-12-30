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
            MethodId = model.MethodId,
            TestProjectId = model.TestProjectId,
            TestAssembly = model.TestAssembly,
            TargetFramework = model.TargetFramework,
            TestId = model.TestId,
            ResultFile = model.ResultFile,
            RepeatNumber = model.RepeatNumber,
            TestName = model.TestName,
            Outcome = model.Outcome,
            Duration = model.Duration,
            ErrorMessage = model.ErrorMessage
        };
    }
}