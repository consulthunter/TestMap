using TestMap.Models.Code;
using TestMap.Persistence.Ef.Entities.Code;

namespace TestMap.Persistence.Ef.Mapping.Code;

public static class MemberMappingExtensions
{
    public static MemberEntity ToEntity(this MemberModel model)
    {
        return new MemberEntity
        {
            ObjectEntityId = model.ObjectEntityId,
            Name = model.Name,
            Kind = model.Kind,
            Attributes = model.Attributes,
            Modifiers = model.Modifiers,
            DocString = model.DocString,
            FullString = model.FullString,
            IsGenerated = model.IsGenerated,
            IsTestMember = model.IsTestMember,
            TestFramework = model.TestFramework,
            TestDetection = model.TestDetection,
            TestDetectionReason = model.TestDetectionReason,
            Location = model.Location,
            Signature = model.Signature,
            OriginKind = model.OriginKind,
            OriginAttemptId = model.OriginAttemptId
        };
    }

    public static MemberModel ToDomain(this MemberEntity entity)
    {
        return new MemberModel(
            entity.Attributes,
            entity.Modifiers,
            entity.Location,
            entity.Id,
            entity.ObjectEntityId,
            entity.Name,
            entity.Kind,
            entity.DocString,
            entity.FullString,
            entity.IsTestMember,
            entity.IsGenerated,
            entity.Signature,
            entity.OriginKind,
            entity.OriginAttemptId
        )
        {
            TestFramework = entity.TestFramework,
            TestDetection = entity.TestDetection,
            TestDetectionReason = entity.TestDetectionReason
        };
    }
}
