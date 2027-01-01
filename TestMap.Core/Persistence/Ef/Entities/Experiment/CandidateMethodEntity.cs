namespace TestMap.Persistence.Ef.Entities.Experiment;

/// <summary>
/// A method that a run works on. What is known about it is in the selection that it came from. A resumed run works on the
/// methods of the run before it, and so points to the selection of that one.
/// </summary>
public class CandidateMethodEntity
{
    public int Id { get; set; }
    public int ExperimentRunId { get; set; }
    public int CandidateInventoryId { get; set; }

    public virtual ExperimentRunEntity? ExperimentRun { get; set; }
    public virtual CandidateInventoryEntity? CandidateInventory { get; set; }

    public virtual ICollection<ExperimentMatrixWorkItemEntity> ExperimentMatrixWorkItems { get; set; } =
        new List<ExperimentMatrixWorkItemEntity>();
}
