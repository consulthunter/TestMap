using System.ComponentModel.DataAnnotations;

namespace TestMap.Persistence.Ef.Entities.Experiment;

public class ExperimentRunEntity
{
    public int Id { get; set; }
    [MaxLength(32)] public string RunUid { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime StartTime { get; set; }
    public DateTime? EndTime { get; set; }
    [MaxLength(100)] public string Objective { get; set; } = string.Empty;
    [MaxLength(100)] public string CandidateSelectionStrategy { get; set; } = string.Empty;
    [MaxLength(4000)] public string Configuration { get; set; } = string.Empty;
    public string ResultsFilePath { get; set; } = string.Empty;
    public int CandidateLimit { get; set; }
    [MaxLength(50)] public string Status { get; set; } = string.Empty;
    [MaxLength(200)] public string ExperimentSeriesId { get; set; } = string.Empty;
    [MaxLength(500)] public string CandidateList { get; set; } = string.Empty;
    [MaxLength(64)] public string CandidateListSha256 { get; set; } = string.Empty;
    [MaxLength(64)] public string TargetManifestSha256 { get; set; } = string.Empty;
    [MaxLength(64)] public string TargetSourceSha256 { get; set; } = string.Empty;
    public DateTime? MaterializedAtUtc { get; set; }
    [MaxLength(50)] public string WorkspaceIntegrityStatus { get; set; } = string.Empty;
    [MaxLength(64)] public string ProvenancePolicyVersion { get; set; } = string.Empty;
    [MaxLength(200)] public string RulesVersion { get; set; } = string.Empty;

    public virtual ICollection<CandidateMethodEntity> CandidateMethods { get; set; } =
        new List<CandidateMethodEntity>();
}
