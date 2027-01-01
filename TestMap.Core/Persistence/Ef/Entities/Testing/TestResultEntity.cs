namespace TestMap.Persistence.Ef.Entities.Testing;

public class TestResultEntity
{
    public int Id { get; set; }
    public int TestRunId { get; set; }

    /// <summary>The test method, empty when no method was found for the result.</summary>
    public int? MethodId { get; set; }

    /// <summary>The project of the assembly, empty when there is none with that name.</summary>
    public int? TestProjectId { get; set; }
    public string TestAssembly { get; set; } = string.Empty;
    public string TargetFramework { get; set; } = string.Empty;

    /// <summary>The id of the test in the result file.</summary>
    public string TestId { get; set; } = string.Empty;
    public string ResultFile { get; set; } = string.Empty;

    /// <summary>Counts results of one id in one file from 0: NUnit gives cases with the same arguments one id.</summary>
    public int RepeatNumber { get; set; }
    public string TestName { get; set; } = string.Empty;
    public string Outcome { get; set; } = string.Empty;
    public TimeSpan Duration { get; set; }
    public string? ErrorMessage { get; set; }

    public virtual TestRunEntity? TestRun { get; set; }
}
