using System.Text.Json.Serialization;

namespace TestMap.Models.Code;

public class ProjectBuildMetadataModel
{
    public List<string> BuildTargets { get; set; } = new();

    /// <summary>The line of the project file that names the build targets.</summary>
    public int? BuildTargetsLine { get; set; }

    public string DefaultBuildTarget { get; set; } = string.Empty;
    public string GlobalJsonPath { get; set; } = string.Empty;
    public string SdkVersion { get; set; } = string.Empty;
    public string RuntimeIdentifier { get; set; } = string.Empty;
    public List<string> RuntimeIdentifiers { get; set; } = new();
    public string TargetPlatformIdentifier { get; set; } = string.Empty;
    public bool IsTestProject { get; set; }

    /// <summary>Why this is a test project, or why it isn't one.</summary>
    public string TestProjectReason { get; set; } = string.Empty;

    /// <summary>The test frameworks that the project uses, by name, also when it holds no test.</summary>
    public List<string> TestFrameworks { get; set; } = new();

    /// <summary>
    /// Whether the code belongs to the tests: a test project, or a library that helps one. No method of it is a target.
    /// </summary>
    [JsonIgnore]
    public bool IsTestCode => IsTestProject || TestFrameworks.Count > 0;

    /// <summary>
    /// Where the answers on tests come from: <c>msbuild</c>, the finished project after all imported files, or
    /// <c>project file</c>, that file alone.
    /// </summary>
    public string ProjectSource { get; set; } = string.Empty;

    /// <summary>Why MSBuild couldn't be asked. Empty when it was.</summary>
    public string ProjectSourceReason { get; set; } = string.Empty;

    public bool UsesWindowsDesktop { get; set; }
    public WindowsRequirementType WindowsRequirement { get; set; } = WindowsRequirementType.Unknown;

    /// <summary>What the project file has that needs Windows, such as "sets UseWPF". Empty when nothing does.</summary>
    public string WindowsRequirementReason { get; set; } = string.Empty;

    public int? WindowsRequirementLine { get; set; }

    public ExecutionSupportType ExecutionSupport { get; set; } = ExecutionSupportType.Unknown;
    public CoverageCollectorType CoverageCollector { get; set; } = CoverageCollectorType.Unknown;
    public string Notes { get; set; } = string.Empty;
}
