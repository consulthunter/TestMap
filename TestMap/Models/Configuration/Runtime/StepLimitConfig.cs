namespace TestMap.Models.Configuration.Runtime;

/// <summary>
/// After how many minutes a command in a container is ended, with everything it started. Each command has its own time: a
/// repository whose tests run in two commands gets it twice.
/// </summary>
public class StepLimitConfig
{
    /// <summary>For each build, and for merging the coverage.</summary>
    public int BuildMinutes { get; set; } = 60;

    public int TestMinutes { get; set; } = 60;

    /// <summary>For each run of Stryker. One that is ended leaves no score, since its report comes last.</summary>
    public int MutationMinutes { get; set; } = 720;
}
