namespace TestMap.Models.Configuration.Runtime;

public class DockerConfig
{
    public string DefaultContext { get; set; } = "";
    public string WindowsContext { get; set; } = "";
    public string WindowsNetwork { get; set; } = "";

    /// <summary>
    /// Parallel Stryker test sessions per validation container. Multiplies with
    /// <see cref="RuntimeConfig.MaxConcurrency"/>, since every project runs its own
    /// container. 0 or less passes no flag, so Stryker picks its own default
    /// (half the CPUs the container sees).
    /// </summary>
    public int StrykerConcurrency { get; set; } = 3;

    public StepLimitConfig Limits { get; set; } = new();

    public DockerImageRegistry Images { get; set; } = new();

    public RepositoryImageConfig RepositoryImages { get; set; } = new();
}

/// <summary>The saved images, one for each repository and commit.</summary>
public class RepositoryImageConfig
{
    /// <summary>
    /// When the saved images take this much, new ones are used and then removed again. 0 or less means no limit.
    /// </summary>
    public int SizeLimitGb { get; set; } = 100;

    /// <summary>
    /// Whether a new image may be built when one of the same commit was saved with another recipe. Otherwise the
    /// repository fails and says so, because results from the two don't belong together.
    /// </summary>
    public bool RebuildChanged { get; set; }
}

public class DockerImageRegistry
{
    public string ValidationSdkAll { get; set; } = "";
    public Dictionary<string, string> AgentTools { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
