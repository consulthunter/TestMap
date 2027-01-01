namespace TestMap.Persistence.Ef.Entities.Code;

/// <summary>A solution names a project. A project can be in several solutions.</summary>
public class SolutionProjectEntity
{
    public int Id { get; set; }
    public int SolutionId { get; set; }
    public int ProjectId { get; set; }
}
