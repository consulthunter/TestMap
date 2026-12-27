using System.ComponentModel.DataAnnotations;

namespace TestMap.Persistence.Ef.Entities.Testing;

/// <summary>
/// One answer about the environment a repository's tests run in: the value, where it came from and why. A
/// repository has one row for each question, from its last baseline run.
/// </summary>
public class EnvironmentRecordEntity
{
    public int Id { get; set; }
    public int ProjectId { get; set; }
    [MaxLength(50)] public string Question { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    [MaxLength(50)] public string Source { get; set; } = string.Empty;
    [MaxLength(2048)] public string File { get; set; } = string.Empty;
    public int? Line { get; set; }
    public string Reason { get; set; } = string.Empty;
    [MaxLength(50)] public string RulesVersion { get; set; } = string.Empty;

    public virtual ProjectEntity? Project { get; set; }
}
