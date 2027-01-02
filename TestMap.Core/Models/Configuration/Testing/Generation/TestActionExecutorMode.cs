namespace TestMap.Models.Configuration.Testing.Generation;

public enum TestActionExecutorMode
{
    BasicExtension,
    ActionAware,

    /// <summary>The answer takes the place of a test that is there.</summary>
    ReplaceTest,

    /// <summary>The answer takes the place of several tests of one class.</summary>
    ReplaceTestGroup
}
