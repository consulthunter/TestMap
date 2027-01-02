namespace TestMap.Services.StaticAnalysis.Enrichment;

/// <summary>The smells that XNoseNext looks for, by the ids that it gives them.</summary>
public static class TestSmellKinds
{
    /// <summary>The one that a whole class has. Every other one belongs to a test.</summary>
    public const string OfAClass = "lack-of-cohesion";

    /// <summary>
    /// What XNoseNext looks at, which isn't always what the name says. Whoever has to remove a smell is told this, because it
    /// decides whether the smell is gone.
    /// </summary>
    public static IReadOnlyDictionary<string, string> OfATest { get; } = new Dictionary<string, string>
    {
        ["assertion-roulette"] = "The test has more than two statements that start with `Assert`.",
        ["bool-in-assert-equal"] = "`Assert.Equal` has `true` or `false` as one of its first two arguments.",
        ["conditional-test"] = "The test has an `if`, an `else`, a `switch` statement or a loop.",
        ["constructor-initialization"] = "There is a class with a constructor inside the test.",
        ["cyclomatic-complexity"] = "The test has ten or more of `if`, `else`, `switch` statements and loops together.",
        ["duplicate-assertion"] =
            "The test has the same call, such as `list.Add`, more than once, whatever the arguments. Assertions don't count.",
        ["eager-test"] =
            "The test calls two or more different methods of the same variable or class. `Assert`, `Console` and `Thread` don't count.",
        ["empty-test"] = "The test has no statement.",
        ["equal-in-assert"] = "The argument of `Assert.True` or `Assert.False` has an equals sign in it, such as in `==`.",
        ["expected-exception"] = "The test has the attribute `ExpectedException`.",
        ["ignored-test"] = "The test is skipped.",
        ["magic-number"] =
            "A call with two arguments or more has a whole number as exactly one of the first two, such as `Assert.Equal(3, count)`.",
        ["obscure-inline-setup"] = "The test declares more than ten local variables.",
        ["redundant-assertion"] = "A call has the same text as its first and its second argument.",
        ["redundant-print"] = "The test writes to the console.",
        ["sensitive-equality"] = "An assertion has `ToString` in its arguments.",
        ["sleepy-test"] = "The test calls `Thread.Sleep`.",
        ["unknown-test"] =
            "The test has no statement that starts with `Assert`, and no call that looks like an assertion of another library."
    };
}
