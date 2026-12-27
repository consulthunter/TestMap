using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Configuration.Testing.FlakyDetection;
using TestMap.Models.Configuration.Testing.MetadataEnrichment;
using TestMap.Models.Testing;

namespace TestMap.Models.Configuration.Testing;

public class TestingConfig
{
    public GenerationConfig GenerationConfig { get; set; } = new();
    public FlakyTestDetectionConfig FlakyTestDetectionConfig { get; set; } = new();
    public MetadataEnrichmentConfig MetadataEnrichmentConfig { get; set; } = new();
    public List<IFrameworkConfig> TestingFrameworks { get; set; } = new();

    /// <summary>
    /// Assertions that a repository wrote itself, and what each checks: "owner/name" to a method and its
    /// kind. A method that isn't listed stays unknown.
    /// </summary>
    public Dictionary<string, Dictionary<string, AssertionKind>> ProjectAssertions { get; set; } = new();
}