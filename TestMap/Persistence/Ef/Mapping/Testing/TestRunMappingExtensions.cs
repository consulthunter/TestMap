using TestMap.Models;
using TestMap.Models.Results;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef.Entities.Testing;
using TestMap.Rules;

namespace TestMap.Persistence.Ef.Mappings;

public static class TestRunMappingExtensions
{
    public static TestRunModel ToDomain(this TestRunEntity entity)
    {
        return new TestRunModel
        {
            DbId = entity.Id,
            RunId = entity.RunId,
            RunDate = entity.RunDate,
            Success = entity.Success,
            Coverage = entity.Coverage,
            MutationScore = entity.MutationScore,
            LogPath = entity.LogPath,
            FailureAnalysis = entity.FailureAnalysis,
            ReportRole = entity.ReportRole,
            RulesVersion = entity.RulesVersion
        };
    }

    public static TestRunEntity ToEntity(this TestRunModel model)
    {
        return new TestRunEntity
        {
            RunId = model.RunId,
            RunDate = model.RunDate,
            Success = model.Success,
            Coverage = model.Coverage,
            MutationScore = model.MutationScore,
            LogPath = model.LogPath,
            FailureAnalysis = model.FailureAnalysis,
            CreatedAt = DateTime.UtcNow,
            ReportRole = model.ReportRole,
            RulesVersion = model.RulesVersion
        };
    }

    public static TestRunEntity ToEntity(this ProjectModel projectModel, bool success, int coverage, string logPath)
    {
        return new TestRunEntity
        {
            RunId = projectModel.ProjectId ?? "",
            RunDate = DateTime.UtcNow.ToString("yyyy-MM-dd"),
            Success = success,
            Coverage = coverage,
            MutationScore = null,
            LogPath = logPath,
            FailureAnalysis = null,
            CreatedAt = DateTime.UtcNow,
            ReportRole = TestReportRole.RepositoryBaseline,
            RulesVersion = RuleVersions.All
        };
    }
}
