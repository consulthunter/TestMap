using System.ComponentModel.DataAnnotations;

namespace TestMap.Persistence.Ef.Entities.Experiment;

/// <summary>A test that an attempt added or changed.</summary>
public class AttemptTestEntity
{
    public int Id { get; set; }
    public int AttemptId { get; set; }
    [MaxLength(500)] public string TestName { get; set; } = string.Empty;

    /// <summary>Null when the test isn't in the code, for example because it didn't compile.</summary>
    public int? MemberId { get; set; }

    /// <summary>How the test reaches the method that the attempt is about. Null when it doesn't.</summary>
    public int? SourceTestMappingId { get; set; }
}
