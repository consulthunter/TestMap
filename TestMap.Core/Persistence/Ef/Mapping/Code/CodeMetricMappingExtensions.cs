using TestMap.Models.Code;
using TestMap.Persistence.Ef.Entities.Code;

namespace TestMap.Persistence.Ef.Mapping.Code;

public static class CodeMetricMappingExtensions
{
    public static CodeMetricEntity ToEntity(this CodeMetricsModel model)
    {
        return new CodeMetricEntity
        {
            ObjectId = model.ObjectId,
            MemberId = model.MemberId,
            MaintainabilityIndex = model.MaintainabilityIndex,
            CyclomaticComplexity = model.CyclomaticComplexity,
            ClassCoupling = model.ClassCoupling,
            DepthOfInheritance = model.DepthOfInheritance,
            SourceLinesOfCode = model.SourceLinesOfCode,
            ExecutableLinesOfCode = model.ExecutableLinesOfCode
        };
    }
}