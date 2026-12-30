using TestMap.Models.AgentTools;
using TestMap.Persistence.Ef.Entities.AgentTools;

namespace TestMap.Persistence.Ef.Mapping.AgentTools;

public static class ToolAttemptGeneratedTestMappingExtensions
{
    public static ToolAttemptGeneratedTestEntity ToEntity(this ToolAttemptGeneratedTest row) => new()
    {
        Id = row.Id,
        ToolAttemptId = row.ToolAttemptId,
        MemberId = row.MemberId,
        MappingId = row.MappingId
    };
}
