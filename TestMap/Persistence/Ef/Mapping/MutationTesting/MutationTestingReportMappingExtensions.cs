using TestMap.Models.Results;
using TestMap.Models.MutationTesting;
using TestMap.Persistence.Ef.Entities.MutationTesting;

namespace TestMap.Persistence.Ef.Mappings;

public static class MutationTestingReportMappingExtensions
{
    public static MutationTestingReportEntity ToEntity(this StrykerMutationResults model,
        int? testRunId,
        double mutationScore,
        MutationTestingReportScope? scope,
        int? sourceProjectId,
        int? testProjectId)
    {
        scope ??= MutationTestingReportScope.SolutionBaseline();
        return new MutationTestingReportEntity
        {
            TestRunId = testRunId,
            ExperimentRunId = scope.ExperimentRunId,
            ScopeKind = scope.ScopeKind,
            IsBaseline = scope.IsBaseline,
            ReportRole = scope.ReportRole,
            SourceProjectId = sourceProjectId,
            TestProjectId = testProjectId,
            TargetFramework = scope.TargetFramework,
            SchemaVersion = model.schemaVersion,
            ProjectRoot = model.projectRoot,
            MutationScore = mutationScore,
            ReportPath = model.SavedReportPath,
            RanAllTests = model.RanAllTests,
            CreatedAt = DateTime.UtcNow
        };
    }
}
