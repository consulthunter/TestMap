namespace TestMap.Models.Experiment;

/// <summary>What a task works on.</summary>
public enum TaskTargetKind
{
    Method,
    Test,
    TestGroup,

    /// <summary>A known bug, such as an issue and the code before its fix.</summary>
    Bug
}
