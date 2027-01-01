namespace TestMap.Models.Code;

/// <summary>How TestMap knows that a member is a test, as saved in <c>members.test_detection</c>.</summary>
public static class TestDetectionSource
{
    /// <summary>The compiler found the attribute's class, and it leads to a test framework.</summary>
    public const string Type = "type";

    /// <summary>The project's packages didn't load, so only the attribute's name was compared.</summary>
    public const string Name = "name";
}
