namespace TestMap.Models.Code;

/// <summary>How sure it is that a call, or a test, reaches a method. A lower value is a better link.</summary>
public enum LinkKind
{
    /// <summary>The code calls the method itself.</summary>
    Direct,

    /// <summary>The test calls it through code of the tests: a helper method, or what a fixture sets up.</summary>
    Helper,

    /// <summary>The call goes to one of several methods, and the code doesn't say which.</summary>
    Possible
}
