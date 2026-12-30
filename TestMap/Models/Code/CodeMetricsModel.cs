namespace TestMap.Models.Code;

public class CodeMetricsModel(
    int? objectId = null,
    int? memberId = null,
    int id = 0,
    int maintainabilityIndex = 0,
    int cyclomaticComplexity = 0,
    int classCoupling = 0,
    int depthOfInheritance = 0,
    int sourceLinesOfCode = 0,
    int executableLinesOfCode = 0)
{
    public int Id { get; set; } = id;

    /// <summary>The type or the method that was measured. Exactly one of the two is set.</summary>
    public int? ObjectId { get; set; } = objectId;
    public int? MemberId { get; set; } = memberId;
    public int MaintainabilityIndex { get; set; } = maintainabilityIndex;
    public int CyclomaticComplexity { get; set; } = cyclomaticComplexity;
    public int ClassCoupling { get; set; } = classCoupling;
    public int DepthOfInheritance { get; set; } = depthOfInheritance;
    public int SourceLinesOfCode { get; set; } = sourceLinesOfCode;
    public int ExecutableLinesOfCode { get; set; } = executableLinesOfCode;
}