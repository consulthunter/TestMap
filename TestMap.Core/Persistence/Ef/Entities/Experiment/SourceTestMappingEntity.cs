using System.ComponentModel.DataAnnotations;
using TestMap.Models.Code;

namespace TestMap.Persistence.Ef.Entities.Experiment;

public class SourceTestMappingEntity
{
    public int Id { get; set; }
    public int SourceMemberId { get; set; }
    public int TestMemberId { get; set; }
    public LinkKind LinkKind { get; set; }
    [MaxLength(100)] public string AccessPathStrategy { get; set; } = string.Empty;
    public int PathLength { get; set; }

    /// <summary>
    /// Whether Stryker's list of tests agrees: true when the test ran one of the method's mutants. Null when the report
    /// doesn't say.
    /// </summary>
    public bool? StrykerAgrees { get; set; }

    /// <summary>The part of the method's mutants that the test ran, from 0 to 1. Null like <see cref="StrykerAgrees"/>.</summary>
    public double? MutantsReached { get; set; }

    public string Summary { get; set; } = string.Empty;
    [MaxLength(50)] public string ResolverVersion { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public virtual ICollection<SourceTestMappingTraceStepEntity> TraceSteps { get; set; } =
        new List<SourceTestMappingTraceStepEntity>();
}
