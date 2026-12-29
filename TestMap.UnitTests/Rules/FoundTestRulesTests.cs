using TestMap.Rules;

namespace TestMap.UnitTests.Rules;

public sealed class FoundTestRulesTests
{
    private const string Project = "tests/Sample.Tests.csproj";
    private int _nextId = 1;

    /// <summary>The names are the ones that xUnit, NUnit and MSTest write into a TRX file.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("N.ParserTests.Reads", "N", "ParserTests")]
    [InlineData("N.Outer+ParserTests.Reads", "N", "ParserTests")]
    [InlineData("N.ParserTests<Int32>.Reads", "N", "ParserTests")]
    [InlineData("N.ParserTests`1[[System.Int32, System]].Reads", "N", "ParserTests")]
    [InlineData("ParserTests.Reads", "", "ParserTests")]
    public void Compare_SameClassAndMethod_IsTheSameTest(string ran, string ns, string name)
    {
        var comparison = FoundTestRules.Compare([Ran(ran), Ran(ran)], [Class(name, ns: ns, methods: Test("Reads"))]);

        Assert.Equal((1, 1, 0), (comparison.Ran, comparison.RanAndFound, comparison.Differences.Count));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Compare_TestFromABaseClass_IsTheOneOfTheBaseClass()
    {
        var comparison = FoundTestRules.Compare(
            [Ran("N.JsonTests.RoundTrips")],
            [
                Class("SerializerTests", isAbstract: true, methods: Test("RoundTrips")),
                Class("TextTests", bases: "SerializerTests"),
                Class("JsonTests", bases: "TextTests")
            ]);

        Assert.Equal(1, comparison.RanAndFound);
        Assert.Empty(comparison.Differences);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Compare_TestThatRanAndWasNotFound_SaysWhatTheCodeHas()
    {
        var known = Class("ParserTests", methods: Helper("Reads"));
        var comparison = FoundTestRules.Compare(
            [Ran("N.ParserTests.Reads"), Ran("N.ParserTests.Writes"), Ran("N.Generated.Runs")], [known]);

        Assert.Equal(0, comparison.RanAndFound);
        Assert.All(comparison.Differences, x => Assert.Equal(FoundTestRules.RanNotFound, x.Kind));
        Assert.Collection(
            comparison.Differences,
            x =>
            {
                Assert.Equal(("N.ParserTests.Reads", Project), (x.Test, x.ProjectPath));
                Assert.Equal(known.Methods[0].MemberId, x.MemberId);
                Assert.StartsWith("The method is there, but no attribute", x.Reason);
            },
            x => Assert.StartsWith("The class has no method of that name", x.Reason),
            x =>
            {
                Assert.Equal("/src/sample.tests.dll", x.ProjectPath);
                Assert.StartsWith("The class isn't in the code", x.Reason);
            });
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Compare_TestThatWasFoundAndGaveNoResult_SaysWhy()
    {
        var comparison = FoundTestRules.Compare(
            [Ran("N.ParserTests.Reads"), new FoundTest("/src/sample.tests.dll N.CaseTests a nice name", "x", false, "Passed")],
            [
                Class("ParserTests", methods: [Test("Reads"), Test("Other")]),
                Class("SpecTests", isAbstract: true, methods: Test("Abstract")),
                Class("CaseTests", methods: Test("Named")),
                Class("LibraryTests", project: "src/Library.csproj", isInTestProject: false, methods: Test("Helps")),
                Class("SilentTests", project: "tests/Silent.csproj", methods: Test("Quiet"))
            ]);

        Assert.Equal("1 of 1 test methods that ran were found; 5 were found and gave no result", comparison.Summary);
        Assert.Equal(
            [
                ("N.ParserTests.Other", "Other tests of its project ran."),
                ("N.SpecTests.Abstract", "Its class is abstract, and no class that inherits from it gave a result for it."),
                ("N.CaseTests.Named", "Its class has results with names of their own, so this one may have run."),
                ("N.LibraryTests.Helps", "Its project isn't a test project."),
                ("N.SilentTests.Quiet", "No test of its project gave a result.")
            ],
            comparison.Differences.Select(x => (x.Test, x.Reason)));
    }

    private static FoundTest Ran(string method)
    {
        return new FoundTest($"/src/sample.tests.dll {method}", $"/src/sample.tests.dll {method}", true, "Passed");
    }

    private AnalyzedMethod Test(string name) => new(_nextId++, name, true);

    private AnalyzedMethod Helper(string name) => new(_nextId++, name, false);

    private static AnalyzedClass Class(
        string name,
        string ns = "N",
        bool isAbstract = false,
        string? bases = null,
        string project = Project,
        bool isInTestProject = true,
        params AnalyzedMethod[] methods)
    {
        return new AnalyzedClass(ns, name, isAbstract, bases == null ? [] : [bases], project, isInTestProject, methods);
    }
}
