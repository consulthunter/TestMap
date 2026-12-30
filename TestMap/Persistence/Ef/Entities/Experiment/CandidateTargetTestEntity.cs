namespace TestMap.Persistence.Ef.Entities.Experiment;

/// <summary>A test that a target consists of.</summary>
public class CandidateTargetTestEntity
{
    public int Id { get; set; }
    public int CandidateInventoryId { get; set; }
    public int TestMemberId { get; set; }
}
