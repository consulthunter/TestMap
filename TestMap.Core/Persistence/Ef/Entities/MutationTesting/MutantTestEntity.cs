namespace TestMap.Persistence.Ef.Entities.MutationTesting;

/// <summary>A test that ran a mutant in one report. One with several cases is here once.</summary>
public class MutantTestEntity
{
    public int MutantResultId { get; set; }
    public int TestMemberId { get; set; }

    /// <summary>Whether it, or one of its cases, failed because of the mutant.</summary>
    public bool Killed { get; set; }
}
