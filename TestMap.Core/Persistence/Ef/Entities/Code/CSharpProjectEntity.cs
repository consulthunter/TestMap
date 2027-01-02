using TestMap.Models.Code;

namespace TestMap.Persistence.Ef.Entities.Code;

public class CSharpProjectEntity
{
    public int Id { get; set; }
    public int SolutionId { get; set; }
    public string FilePath { get; set; } = string.Empty;
    public List<string> BuildTargets { get; set; } = new();
    public string DefaultBuildTarget { get; set; } = string.Empty;
    public ProjectBuildMetadataModel BuildMetadata { get; set; } = new();

    /// <summary>The answer of the rule for test projects. Its reason is in the metadata.</summary>
    public bool IsTestProject { get; set; }
}