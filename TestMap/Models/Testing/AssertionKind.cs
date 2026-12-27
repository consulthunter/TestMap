namespace TestMap.Models.Testing;

/// <summary>
/// What one assertion checks. The kinds are those of the strength labels in "All Smoke, No Alarm"
/// (Banik, Chowdhury and Shamim, 2026); which C# method has which kind is TestMap's own reading.
/// </summary>
public enum AssertionKind
{
    /// <summary>An assertion whose kind isn't known, such as a project's own. Never a guess.</summary>
    Unknown,

    /// <summary>Something exists, isn't null or isn't empty, or the code ran without an exception.</summary>
    Existence,

    /// <summary>A condition is true or false.</summary>
    Boolean,

    /// <summary>A result equals a value, or is compared with one.</summary>
    Value,

    /// <summary>An error is raised.</summary>
    Error,

    /// <summary>Something is contained in a text or a collection, or a text matches.</summary>
    Containment,

    /// <summary>A result has a type.</summary>
    Type,

    /// <summary>A mock was called, or wasn't.</summary>
    Mock,

    /// <summary>A result matches a stored snapshot.</summary>
    Snapshot
}
