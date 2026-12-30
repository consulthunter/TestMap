namespace TestMap.Persistence.Ef.Entities.MutationTesting;

public class MutationTestingReportEntity
{
    public int Id { get; set; }
    public int? TestRunId { get; set; }
    public int? ExperimentRunId { get; set; }
    public string ScopeKind { get; set; } = "Solution";
    public bool IsBaseline { get; set; }
    public string ReportRole { get; set; } = TestMap.Models.Testing.TestReportRole.RepositoryBaseline;
    public int? SourceProjectId { get; set; }
    public int? TestProjectId { get; set; }
    public string TargetFramework { get; set; } = string.Empty;
    public string SchemaVersion { get; set; } = string.Empty;
    public string ProjectRoot { get; set; } = string.Empty;
    public double MutationScore { get; set; }
    public string? ReportPath { get; set; }
    public bool RanAllTests { get; set; }
    public DateTime? CreatedAt { get; set; }

    public virtual TestMap.Persistence.Ef.Entities.Testing.TestRunEntity? TestRun { get; set; }
    public virtual ICollection<MutantResultEntity> Results { get; set; } = new List<MutantResultEntity>();
}
