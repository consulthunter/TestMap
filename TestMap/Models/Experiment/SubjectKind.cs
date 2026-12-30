namespace TestMap.Models.Experiment;

/// <summary>What a task works on, and so what a selection chooses.</summary>
public enum SubjectKind
{
    /// <summary>A method of production code.</summary>
    Method,

    /// <summary>An existing test.</summary>
    Test,

    /// <summary>Several existing tests that belong together, such as those that check the same thing.</summary>
    TestGroup,

    /// <summary>A bug that is known, such as one with an issue and a fix.</summary>
    Bug
}
