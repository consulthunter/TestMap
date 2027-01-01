using TestMap.Models.Code;

namespace TestMap.Persistence.Ef.Entities.Code;

public class FileEntity : IHasOrigin
{
    public int Id { get; set; }
    public int CSharpProjectId { get; set; }
    public List<string> UsingStatements { get; set; } = new();
    public string FilePath { get; set; } = string.Empty;
    public string OriginKind { get; set; } = MemberOrigin.Baseline;
    public int? OriginAttemptId { get; set; }
}