using System.ComponentModel.DataAnnotations;

namespace TestMap.Persistence.Ef.Entities.Testing;

/// <summary>
/// A test that ran and wasn't found in the code, or was found and never ran, in the last run of the repository's own tests.
/// </summary>
public class TestDetectionDifferenceEntity
{
    public int Id { get; set; }
    public int TestRunId { get; set; }
    [MaxLength(50)] public string Kind { get; set; } = string.Empty;
    public string Test { get; set; } = string.Empty;

    /// <summary>The project of the test, empty when the results name an assembly that no project makes.</summary>
    public int? TestProjectId { get; set; }

    public string TestAssembly { get; set; } = string.Empty;

    public int? MemberId { get; set; }
    public string Reason { get; set; } = string.Empty;
}
