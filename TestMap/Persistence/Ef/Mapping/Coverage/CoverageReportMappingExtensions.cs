using TestMap.Models.Coverage;
using TestMap.Persistence.Ef.Entities.Coverage;

namespace TestMap.Persistence.Ef.Mappings;

public static class CoverageReportMappingExtensions
{
    public static CoverageReportEntity ToEntity(this CoverageReportModel model, int projectId)
    {
        return new CoverageReportEntity
        {
            ProjectId = projectId,
            LineRate = SanitizeDouble(model.LineRate),
            BranchRate = SanitizeDouble(model.BranchRate),
            Complexity = SanitizeDouble(model.ComplexityValue),
            Version = model.Version,
            Timestamp = model.Timestamp,
            RunId = model.RunId,
            CollectionStatus = model.CollectionStatus,
            CollectionReason = model.CollectionReason,
            SuccessfulCollector = model.SuccessfulCollector,
            CollectionMetadataJson = model.CollectionMetadataJson,
            HasUsableCoverage = model.HasUsableCoverage,
            LineCountsAvailable = model.LineCountsAvailable,
            BranchCountsAvailable = model.BranchCountsAvailable,
            MeasurementPolicyVersion = model.MeasurementPolicyVersion,
            RawObjectCount = model.RawObjectCount,
            MappedObjectCount = model.MappedObjectCount,
            RawMemberCount = model.RawMemberCount,
            MappedMemberCount = model.MappedMemberCount,
            LinesCovered = model.LinesCovered,
            LinesValid = model.LinesValid,
            BranchesCovered = model.BranchesCovered,
            BranchesValid = model.BranchesValid,
            CreatedAt = DateTime.UtcNow,
            ScopeKind = model.ScopeKind,
            ReportRole = model.ReportRole,
            ExperimentRunId = model.ExperimentRunId,
            SourceProjectPath = model.SourceProjectPath,
            TestProjectPath = model.TestProjectPath,
            TargetFramework = model.TargetFramework
        };
    }

    private static double SanitizeDouble(double value)
    {
        return double.IsFinite(value) ? value : 0.0;
    }
}
