namespace TestMap.Persistence.Ef.Entities.MutationTesting;

/// <summary>What one report says about a mutant.</summary>
public class MutantResultEntity
{
    public int Id { get; set; }
    public int MutationTestingReportId { get; set; }
    public int MutantId { get; set; }

    /// <summary>Stryker's number. Another report can give the same number to another mutant.</summary>
    public string StrykerMutantId { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;
    public string StatusReason { get; set; } = string.Empty;
    public bool IsStatic { get; set; }

    /// <summary>
    /// How many tests that TestMap didn't find in the code reached the mutant. Null when Stryker doesn't say which tests
    /// did.
    /// </summary>
    public int? OtherTestsReached { get; set; }

    /// <summary>How many of those killed it.</summary>
    public int? OtherTestsKilled { get; set; }

    public virtual MutationTestingReportEntity? MutationTestingReport { get; set; }
    public virtual MutantEntity? Mutant { get; set; }
    public virtual ICollection<MutantTestEntity> Tests { get; set; } = new List<MutantTestEntity>();
}
