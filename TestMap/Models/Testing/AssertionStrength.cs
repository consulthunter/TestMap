namespace TestMap.Models.Testing;

/// <summary>
/// How strong the checks of a test are. Adapted from "All Smoke, No Alarm" (Banik, Chowdhury and Shamim,
/// 2026). Docs/ASSERTIONS.md has the rules.
/// </summary>
public enum AssertionStrength
{
    /// <summary>The test checks something, but nothing TestMap knows the kind of.</summary>
    Unknown,

    /// <summary>Weak: no assertion.</summary>
    W1,

    /// <summary>Weak: only that something exists.</summary>
    W2,

    /// <summary>Weak: only that something is true or false.</summary>
    W3,

    /// <summary>Weak: only that a mock was called, or wasn't.</summary>
    W4,

    /// <summary>Weak: only that a stored snapshot matches.</summary>
    W5,

    /// <summary>Strong: a value.</summary>
    S1,

    /// <summary>Strong: an error, containment or a type.</summary>
    S2,

    /// <summary>Strong: two or more of value, error, containment and type.</summary>
    S3
}
