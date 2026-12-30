using TestMap.Models.Code;
using TestMap.Persistence.Ef.Entities.Code;

namespace TestMap.Persistence.Ef.Mapping.Code;

public static class InvocationMappingExtensions
{
    public static InvocationEntity ToEntity(this InvocationModel model)
    {
        return new InvocationEntity
        {
            MemberId = model.MemberId,
            InvokedMemberId = model.InvokedMemberId,
            LinkKind = model.LinkKind,
            Location = model.Location,
            FullString = model.FullString,
            ContentHash = model.ContentHash
        };
    }
}
