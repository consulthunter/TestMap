namespace TestMap.Models.Testing;

/// <summary>Where the assertions of a test were read from.</summary>
public enum AssertionBasis
{
    /// <summary>The test as part of its project, where names lead to their packages and helper methods.</summary>
    Project,

    /// <summary>The code of the test alone, because it was never applied or didn't compile.</summary>
    Text
}

/// <summary>The assertions of one test and where they were read from.</summary>
public sealed record TestAssertions(AssertionCounts Counts, AssertionBasis Basis)
{
    /// <summary>The assertions of all these tests together; null when there are none.</summary>
    public static TestAssertions? Sum(IEnumerable<TestAssertions> tests)
    {
        return tests.Aggregate(
            (TestAssertions?)null,
            (sum, test) => sum == null ? test : sum with { Counts = sum.Counts + test.Counts });
    }
}
