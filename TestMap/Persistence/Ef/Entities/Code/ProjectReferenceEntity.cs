namespace TestMap.Persistence.Ef.Entities.Code;

/// <summary>A project refers to another project of the repository.</summary>
public class ProjectReferenceEntity
{
    public int Id { get; set; }
    public int ProjectId { get; set; }
    public int ReferencedProjectId { get; set; }
}
