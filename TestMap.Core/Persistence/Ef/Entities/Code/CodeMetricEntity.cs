namespace TestMap.Persistence.Ef.Entities.Code;

public class CodeMetricEntity
{
    public int Id { get; set; }

    /// <summary>The type or the method that was measured. Exactly one of the two is set.</summary>
    public int? ObjectId { get; set; }
    public int? MemberId { get; set; }
    public int MaintainabilityIndex { get; set; }
    public int CyclomaticComplexity { get; set; }
    public int ClassCoupling { get; set; }
    public int DepthOfInheritance { get; set; }
    public int SourceLinesOfCode { get; set; }
    public int ExecutableLinesOfCode { get; set; }
}