namespace TestMap.Models.Testing;

public class TestResultModel
{
    public string RunId { get; set; } = "";
    public string RunDate { get; set; } = "";

    /// <summary>The test method, or null when no method was found for the result.</summary>
    public int? MethodId { get; set; }

    /// <summary>The project of the assembly, or null when there is none with that name.</summary>
    public int? TestProjectId { get; set; }

    public string TestAssembly { get; set; } = "";
    public string TargetFramework { get; set; } = "";

    /// <summary>The id of the test in the result file.</summary>
    public string TestId { get; set; } = "";

    public string ResultFile { get; set; } = "";

    /// <summary>Counts results of one id in one file from 0: NUnit gives cases with the same arguments one id.</summary>
    public int RepeatNumber { get; set; }

    public string TestName { get; set; } = "";
    public string Outcome { get; set; } = "";
    public TimeSpan Duration { get; set; }
    public string? ErrorMessage { get; set; }
}