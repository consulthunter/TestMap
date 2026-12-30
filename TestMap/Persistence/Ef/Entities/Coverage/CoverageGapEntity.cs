namespace TestMap.Persistence.Ef.Entities.Coverage;

public class CoverageGapEntity
{
    public int Id { get; set; }
    public int MemberCoverageId { get; set; }
    public int LineNumber { get; set; }
    public int Hits { get; set; }
    public string ConditionCoverage { get; set; } = string.Empty;
    public string GapKind { get; set; } = string.Empty;
    public string SourceText { get; set; } = string.Empty;

    public virtual MemberCoverageEntity? MemberCoverage { get; set; }
}