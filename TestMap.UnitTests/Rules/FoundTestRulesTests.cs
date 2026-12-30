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
    [InlineData("N.Outer+ParserTests.Reads", "N.Outer", "ParserTests")]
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

    /// <summary>Inner classes often share a name, such as one for each method that is tested.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Compare_InnerClassesThatShareAName_AreToldApartByTheirOuterClass()
    {
        var reader = Class("Empty", "N.ReaderTests", methods: Test("Throws"));
        var writer = Class("Empty", "N.WriterTests", methods: Test("Throws"));

        var comparison = FoundTestRules.Compare([Ran("N.WriterTests+Empty.Throws")], [reader, writer]);

        var difference = Assert.Single(comparison.Differences);
        Assert.Equal(("N.ReaderTests.Empty.Throws", reader.Methods[0].MemberId), (difference.Test, difference.MemberId!.Value));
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
                Assert.Equal(Project, x.ProjectPath);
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
                ("N.CaseTests.Named", "Its class has results that match no method, so this one may have run."),
                ("N.LibraryTests.Helps", "Its project isn't a test project."),
                ("N.SilentTests.Quiet", "No test of its project gave a result.")
            ],
            comparison.Differences.Select(x => (x.Test, x.Reason)));
    }

    /// <summary>The same test file can be part of several projects, and the results name the assembly.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Compare_ClassOfSeveralProjects_NamesTheProjectThatRanTheTest()
    {
        var comparison = FoundTestRules.Compare(
            [Ran("N.ParserTests.Writes", "/src/bin/debug/net9.0/new.tests.dll")],
            [Class("ParserTests", project: "tests/Old.Tests.csproj"), Class("ParserTests", project: "tests/New.Tests.csproj")]);

        Assert.Equal("tests/New.Tests.csproj", Assert.Single(comparison.Differences).ProjectPath);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Compare_ProjectWithSeveralFrameworks_SaysThatTheCodeIsReadForOne()
    {
        const string note = "for one, and the project lists several.";
        AnalyzedClass[] classes = [Class("ReaderTests", methods: [Test("Reads"), Test("OnlyOnOldDotNet")])
            with { Frameworks = ["net472", "net9.0"] }];

        var comparison = FoundTestRules.Compare(
            [Ran("N.ReaderTests.Reads"), Ran("N.SpanTests.Slices")], classes);

        Assert.Equal(
            ["N.SpanTests.Slices", "N.ReaderTests.OnlyOnOldDotNet"],
            comparison.Differences.Select(x => x.Test));
        Assert.All(comparison.Differences, x => Assert.EndsWith(note, x.Reason));
    }

    /// <summary>NUnit's <c>TestName = "ReadsAnEmptyFile"</c> looks like a method, and the results don't tell them apart.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Compare_OwnNameThatLooksLikeAMethod_IsSaidForTheTestWithoutAResult()
    {
        var comparison = FoundTestRules.Compare(
            [Ran("N.ParserTests.ReadsAnEmptyFile")], [Class("ParserTests", methods: Test("Reads"))]);

        Assert.Collection(
            comparison.Differences,
            x => Assert.Contains("the test has a name of its own", x.Reason),
            x => Assert.Equal("Its class has results that match no method, so this one may have run.", x.Reason));
    }

    private static FoundTest Ran(string method, string assembly = "/src/sample.tests.dll")
    {
        return new FoundTest($"{assembly} {method}", $"{assembly} {method}", true, "Passed");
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
        return new AnalyzedClass(ns.Length == 0 ? name : $"{ns}.{name}", name, isAbstract, bases == null ? [] : [bases], project, isInTestProject, ["net8.0"], methods);
    }
}
