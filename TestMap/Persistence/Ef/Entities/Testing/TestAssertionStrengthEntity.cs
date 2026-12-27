using System.ComponentModel.DataAnnotations;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Entities.Experiment;

namespace TestMap.Persistence.Ef.Entities.Testing;

/// <summary>
/// The assertions of one test. It belongs to the test's member, or to the run of a generated test: two
/// attempts may give their tests the same name, and then share a member.
/// </summary>
public class TestAssertionStrengthEntity
{
    public int Id { get; set; }
    public int? MemberId { get; set; }
    public int? GeneratedTestExecutionId { get; set; }
    public int AssertionCount { get; set; }
    [MaxLength(16)] public string AssertionStrength { get; set; } = string.Empty;
    public int ExistenceCount { get; set; }
    public int BooleanCount { get; set; }
    public int ValueCount { get; set; }
    public int ErrorCount { get; set; }
    public int ContainmentCount { get; set; }
    public int TypeCount { get; set; }
    public int MockCount { get; set; }
    public int SnapshotCount { get; set; }
    public int UnknownCount { get; set; }
    public int AlwaysTrueCount { get; set; }
    public int HelperCount { get; set; }
    [MaxLength(16)] public string Basis { get; set; } = string.Empty;
    [MaxLength(64)] public string StrengthRules { get; set; } = string.Empty;

    public virtual MemberEntity? Member { get; set; }
    public virtual GeneratedTestExecutionEntity? GeneratedTestExecution { get; set; }
}
