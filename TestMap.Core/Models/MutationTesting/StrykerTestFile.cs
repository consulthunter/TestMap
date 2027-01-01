namespace TestMap.Models.MutationTesting;

/// <summary>The tests that Stryker found in a file. A test with several cases is there once for each.</summary>
public class StrykerTestFile
{
    /// <summary>Null when Stryker left it out.</summary>
    public string? source { get; set; }

    public List<StrykerTest> tests { get; set; } = new();
}

public class StrykerTest
{
    public string id { get; set; } = string.Empty;
    public string name { get; set; } = string.Empty;

    /// <summary>Null when Stryker doesn't know where the test is.</summary>
    public StrykerLocation? location { get; set; }
}
