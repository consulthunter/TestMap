using TestMap.Models.Results;
using TestMap.Persistence.Ef.Entities.Testing;

namespace TestMap.Persistence.Ef.Mappings;

public static class TestSmellMappingExtensions
{
    public static TestSmellEntity ToEntity(this TestSmellModel model)
    {
        return new TestSmellEntity
        {
            ProjectId = model.ProjectId,
            MemberId = model.MemberId,
            ObjectId = model.ObjectId,
            SmellId = model.SmellId,
            SmellName = model.SmellName,
            Message = model.Message,
            FilePath = model.FilePath,
            Line = model.Line,
            Column = model.Column,
            ContainingTypeName = model.ContainingTypeName,
            TestMethodName = model.TestMethodName,
            AnalyzedAtUtc = model.AnalyzedAtUtc,
            CreatedAt = model.CreatedAt == default ? DateTime.UtcNow : model.CreatedAt
        };
    }
}