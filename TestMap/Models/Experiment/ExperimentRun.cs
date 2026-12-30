namespace TestMap.Models.Experiment;

/// <summary>
/// Represents a complete experiment run across multiple providers and strategies.
/// </summary>
public class ExperimentRun
{
    public int Id { get; set; }
    public string RunUid { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public DateTime StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }

    /// <summary>The name of the task.</summary>
    public string Task { get; set; } = string.Empty;
    public string CandidateSelectionStrategy { get; set; } = string.Empty;
    public string ConfigurationJson { get; set; } = string.Empty;
    public string ResultsFilePath { get; set; } = string.Empty;
    public int CandidateLimit { get; set; }
    public string Status { get; set; } = string.Empty;
    public string ExperimentSeriesId { get; set; } = string.Empty;

    /// <summary>The saved list of methods that the run made or used: its name and file. Empty when it used none.</summary>
    public string CandidateList { get; set; } = string.Empty;

    /// <summary>The checksum of that file.</summary>
    public string CandidateListSha256 { get; set; } = string.Empty;

    public string TargetId { get; set; } = string.Empty;
    public string RepositoryIdentity { get; set; } = string.Empty;
    public string RequestedCommit { get; set; } = string.Empty;
    public string ResolvedCommit { get; set; } = string.Empty;
    public string TargetManifestSha256 { get; set; } = string.Empty;
    public string TargetSourceSha256 { get; set; } = string.Empty;
    public DateTime? MaterializedAtUtc { get; set; }
    public string WorkspaceIntegrityStatus { get; set; } = string.Empty;
    public string ProvenancePolicyVersion { get; set; } = string.Empty;

    /// <summary>The rules that this run decided with, see Docs/reference/rules.md.</summary>
    public string RulesVersion { get; set; } = string.Empty;

    public virtual ICollection<CandidateMethod> CandidateMethods { get; set; } = new List<CandidateMethod>();
}
