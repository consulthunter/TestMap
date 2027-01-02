using System.ComponentModel.DataAnnotations;

namespace TestMap.Persistence.Ef.Entities.Experiment;

/// <summary>A condition that the task had for an attempt, and whether it held. Adding tests has none.</summary>
public class AttemptCheckEntity
{
    public int Id { get; set; }
    public int AttemptId { get; set; }
    [MaxLength(100)] public string Name { get; set; } = string.Empty;

    /// <summary>Null when it couldn't be looked at.</summary>
    public bool? Held { get; set; }
    public double? BeforeValue { get; set; }
    public double? AfterValue { get; set; }
    public string Detail { get; set; } = string.Empty;
}
