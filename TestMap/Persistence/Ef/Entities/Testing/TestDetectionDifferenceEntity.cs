using System.ComponentModel.DataAnnotations;

namespace TestMap.Persistence.Ef.Entities.Testing;

/// <summary>
/// A test that ran and wasn't found in the code, or was found and never ran, in the last run of the repository's own tests.
/// </summary>
public class TestDetectionDifferenceEntity
{
    public int Id { get; set; }
    public int ProjectId { get; set; }
    public string RunId { get; set; } = string.Empty;
    [MaxLength(50)] public string Kind { get; set; } = string.Empty;
    public string Test { get; set; } = string.Empty;

    /// <summary>The project file, or the test assembly when the class isn't in the code.</summary>
    public string TestProject { get; set; } = string.Empty;

    public int? MemberId { get; set; }
    public string Reason { get; set; } = string.Empty;

    public virtual ProjectEntity? Project { get; set; }
}
