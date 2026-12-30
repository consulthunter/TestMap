namespace TestMap.Rules;

/// <summary>
/// Marks a function that decides something a result depends on, with the text of that rule beside it.
/// <see cref="RulesPage"/> writes Docs/reference/rules.md from these, so a rule and its description are changed together.
///
/// A rule is a decision that changes which environment tests run in, which methods are chosen, or what is
/// reported about a test. Paths, mounts and folder names are just code and get no attribute.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RuleAttribute(RuleGroup group, int order, string id, string question) : Attribute
{
    public RuleGroup Group { get; } = group;

    /// <summary>The place within the group on the page.</summary>
    public int Order { get; } = order;

    /// <summary>The short name, also stored as the question of an environment record.</summary>
    public string Id { get; } = id;

    public string Question { get; } = question;

    /// <summary>What decides, in order. The first one that applies wins.</summary>
    public string[] Steps { get; init; } = [];

    /// <summary>What a reader could easily get wrong.</summary>
    public string[] Notes { get; init; } = [];

    /// <summary>Where the answer and its reason are stored.</summary>
    public string Recorded { get; init; } = string.Empty;
}

public enum RuleGroup
{
    Tests,
    Environment,
    Selection,
    Tasks,
    Outcome
}
