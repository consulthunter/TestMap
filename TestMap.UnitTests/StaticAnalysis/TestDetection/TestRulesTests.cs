using Microsoft.CodeAnalysis;
using TestMap.Models.Code;
using TestMap.Rules;
using TestMap.Services.StaticAnalysis.TestDetection;

namespace TestMap.UnitTests.StaticAnalysis.TestDetection;

public sealed class TestRulesTests
{
    /// <summary>xUnit and NUnit both have <c>Theory</c>. The class behind it tells them apart.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Detect_Theory_IsOfTheFrameworkWhoseClassItIs()
    {
        var inXUnit = Detect("using Xunit; class C { [Theory] public void M() { } }", FrameworkAssemblies.XUnit);
        var inNUnit = Detect("using NUnit.Framework; class C { [Theory] public void M() { } }", FrameworkAssemblies.NUnit);

        Assert.Equal(
            new DetectedTest(true, "xUnit", TestDetectionSource.Type, "[Theory] is Xunit.FactAttribute from xunit.core."),
            inXUnit);
        Assert.Equal(
            new DetectedTest(
                true, "NUnit", TestDetectionSource.Type,
                "[Theory] is NUnit.Framework.Interfaces.ITestBuilder from nunit.framework."),
            inNUnit);
    }

    /// <summary>The attributes that a list of names always missed.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("xUnit", "class RetryFactAttribute : Xunit.FactAttribute { }", "RetryFact")]
    [InlineData("xUnit", "class SlowAttribute : RetryFactAttribute { } class RetryFactAttribute : Xunit.FactAttribute { }", "Slow")]
    [InlineData("xUnit v3", "class OwnAttribute : System.Attribute, Xunit.v3.IFactAttribute { }", "Own")]
    [InlineData("NUnit", "class PropertyAttribute : NUnit.Framework.NUnitAttribute, NUnit.Framework.Interfaces.ISimpleTestBuilder { }", "Property")]
    [InlineData("NUnit", "", "NUnit.Framework.TestCase(1)")]
    [InlineData("MSTest", "", "Microsoft.VisualStudio.TestTools.UnitTesting.DataTestMethod")]
    [InlineData("TUnit", "", "TUnit.Core.Test")]
    public void Detect_AttributeThatLeadsToAFramework_IsATest(string framework, string declaration, string attribute)
    {
        var reference = framework switch
        {
            "xUnit" => FrameworkAssemblies.XUnit,
            "xUnit v3" => FrameworkAssemblies.XUnit3,
            "NUnit" => FrameworkAssemblies.NUnit,
            "MSTest" => FrameworkAssemblies.MSTest,
            _ => FrameworkAssemblies.TUnit
        };

        var test = Detect($"{declaration} class C {{ [{attribute}] public void M() {{ }} }}", reference);

        Assert.True(test.IsTest);
        Assert.Equal(framework.Split(' ')[0], test.Framework);
        Assert.Equal(TestDetectionSource.Type, test.Source);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("class TestAttribute : System.Attribute { } class C { [Test] public void M() { } }")]
    [InlineData("class C { [NUnit.Framework.SetUp] public void M() { } }")]
    [InlineData("class C { [Missing] public void M() { } }")]
    [InlineData("class C { public void M() { } }")]
    public void Detect_AnythingElse_IsNoTest(string source)
    {
        Assert.Equal(DetectedTest.None, Detect(source, FrameworkAssemblies.NUnit));
    }

    /// <summary>Without its packages, nothing of a project's framework compiles. Then the names count.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("using Xunit; class C { [Fact] public void M() { } }", "", "xUnit")]
    [InlineData("class C { [TestMethod] public void M() { } }", "", "MSTest")]
    [InlineData("class C { [DataTestMethodAttribute] public void M() { } }", "", "MSTest")]
    [InlineData("class C { [Theory] public void M() { } }", "xUnit", "xUnit")]
    [InlineData("class C { [Theory] public void M() { } }", "NUnit", "NUnit")]
    [InlineData("class C { [Test] public void M() { } }", "TUnit,xUnit", "TUnit")]
    [InlineData("class C { [NUnit.Framework.Theory] public void M() { } }", "xUnit", "NUnit")]
    [InlineData("class RetryAttribute : FactAttribute { } class C { [Retry] public void M() { } }", "", "xUnit")]
    [InlineData("class RetryAttribute : Xunit.TheoryAttribute { } class C { [Retry] public void M() { } }", "NUnit", "xUnit")]
    public void Detect_WhenThePackagesDidNotLoad_ComparesNames(string source, string projectFrameworks, string expected)
    {
        var test = Detect(source, projectFrameworks.Split(',', StringSplitOptions.RemoveEmptyEntries));

        Assert.True(test.IsTest);
        Assert.Equal(expected, test.Framework);
        Assert.Equal(TestDetectionSource.Name, test.Source);
        Assert.EndsWith("was compared by name, because the compiler didn't find its class.", test.Reason);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("", "xUnit and NUnit have that name, and the project names neither.")]
    [InlineData("MSTest", "xUnit and NUnit have that name, and the project names neither.")]
    [InlineData("NUnit,xUnit", "xUnit and NUnit have that name, and the project uses them all.")]
    public void Detect_WhenNothingTellsTwoFrameworksApart_LeavesTheFrameworkEmptyWithAReason(
        string projectFrameworks, string reason)
    {
        var test = Detect(
            "class C { [Theory] public void M() { } }",
            projectFrameworks.Split(',', StringSplitOptions.RemoveEmptyEntries));

        Assert.True(test.IsTest);
        Assert.Empty(test.Framework);
        Assert.EndsWith(reason, test.Reason);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void FrameworkOfClass_IsTheOneOfMostTests()
    {
        Assert.Equal("xUnit", TestRules.FrameworkOfClass([Of("NUnit"), Of("xUnit"), Of(""), Of("xUnit"), DetectedTest.None]));
        Assert.Equal("NUnit", TestRules.FrameworkOfClass([Of("xUnit"), Of("NUnit")]));
        Assert.Empty(TestRules.FrameworkOfClass([Of(""), DetectedTest.None]));

        static DetectedTest Of(string framework) => new(true, framework, TestDetectionSource.Type, "reason");
    }

    private static DetectedTest Detect(string source, params MetadataReference[] references)
    {
        return TestRules.Detect(MethodOf(FrameworkAssemblies.Compile(source, references)), []);
    }

    private static DetectedTest Detect(string source, IReadOnlyCollection<string> projectFrameworks)
    {
        return TestRules.Detect(MethodOf(FrameworkAssemblies.Compile(source)), projectFrameworks);
    }

    private static ISymbol MethodOf(Compilation compilation)
    {
        return compilation.GetTypeByMetadataName("C")!.GetMembers("M").Single();
    }
}
