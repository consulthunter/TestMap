using TestMap.Models.Coverage;
using TestMap.Persistence.Ef.Entities.Coverage;

namespace TestMap.Persistence.Ef.Mappings;

public static class ObjectCoverageMappingExtensions
{
    public static ObjectCoverageEntity ToEntity(this ObjectCoverageModel model, int? objectId, int coverageReportId)
    {
        return new ObjectCoverageEntity
        {
            ObjectId = objectId,
            CoverageReportId = coverageReportId,
            SourceOrdinal = model.SourceOrdinal,
            PackageName = model.PackageName,
            Name = model.Name,
            Filename = model.Filename,
            AttributionStatus = model.AttributionStatus,
            AttributionReason = model.AttributionReason,
            LineRate = SanitizeDouble(model.LineRate),
            BranchRate = SanitizeDouble(model.BranchRate),
            LinesCovered = model.LinesCovered,
            LinesValid = model.LinesValid,
            BranchesCovered = model.BranchesCovered,
            BranchesValid = model.BranchesValid,
            LineCountsAvailable = model.LineCountsAvailable,
            BranchCountsAvailable = model.BranchCountsAvailable,
            Complexity = SanitizeDouble(model.ComplexityValue)
        };
    }

    private static double SanitizeDouble(double value)
    {
        return double.IsFinite(value) ? value : 0.0;
    }
}
