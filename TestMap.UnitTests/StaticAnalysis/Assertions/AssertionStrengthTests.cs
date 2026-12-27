using TestMap.Models.Configuration.Testing;
using TestMap.Models.Testing;
using TestMap.Services.StaticAnalysis.Assertions;

namespace TestMap.UnitTests.StaticAnalysis.Assertions;

/// <summary>Small samples with the counts and the label they get. They need no Docker and no database.</summary>
[Trait("Category", "Unit")]
public sealed class AssertionStrengthTests
{
    private const string Fluent = "FluentAssertions";
    private const string Shouldly = "Shouldly";
    private const string NUnit = "NUnit.Framework";
    private const string MSTest = "Microsoft.VisualStudio.TestTools.UnitTesting";

    [Theory]
    [InlineData("var x = number + 1;", "", AssertionStrength.W1)]
    [InlineData("Assert.NotNull(thing);", "existence=1", AssertionStrength.W2)]
    [InlineData("Assert.True(flag);", "boolean=1", AssertionStrength.W3)]
    [InlineData("Assert.True(flag); Assert.NotNull(thing);", "existence=1;boolean=1", AssertionStrength.W3)]
    [InlineData("Assert.Equal(3, number); Assert.NotNull(thing);", "existence=1;value=1", AssertionStrength.S1)]
    [InlineData("Assert.Throws<Exception>(() => { });", "error=1", AssertionStrength.S2)]
    [InlineData("Assert.Contains(3, list);", "containment=1", AssertionStrength.S2)]
    [InlineData("Assert.IsType<string>(thing);", "type=1", AssertionStrength.S2)]
    [InlineData("Assert.Contains(3, list); Assert.Equal(3, number);", "value=1;containment=1", AssertionStrength.S3)]
    [InlineData("Assert.Contains(3, list); Assert.IsType<string>(thing);", "containment=1;type=1",
        AssertionStrength.S3)]
    // An unknown assertion could be a strong one, but it can't make a strong label weaker.
    [InlineData("Assert.Fail(\"x\"); Assert.NotNull(thing);", "existence=1;unknown=1", AssertionStrength.Unknown)]
    [InlineData("Assert.Fail(\"x\"); Assert.Equal(3, number);", "value=1;unknown=1", AssertionStrength.S1)]
    public void Label_FollowsTheStrongestKinds(string body, string counts, AssertionStrength strength)
    {
        Check(AssertionSample.Compile(body), counts, strength);
    }

    [Fact]
    public void Label_TellsMocksAndSnapshotsApart()
    {
        Check(
            AssertionSample.Compile("new Mock<List<int>>().Verify(x => x.Clear());", "Moq"),
            "mock=1",
            AssertionStrength.W4);
        Check(
            AssertionSample.Compile("Snapshooter.Xunit.Snapshot.Match(thing);"),
            "snapshot=1",
            AssertionStrength.W5);
    }

    [Theory]
    [InlineData("number == 3", "value")]
    [InlineData("!(number != 3)", "value")]
    [InlineData("number > 3", "value")]
    [InlineData("text.Equals(\"abc\")", "value")]
    [InlineData("list.SequenceEqual(new[] { 1 })", "value")]
    [InlineData("number is 3", "value")]
    [InlineData("number is > 3 and < 5", "value")]
    [InlineData("thing == null", "existence")]
    [InlineData("thing is not null", "existence")]
    [InlineData("((int?)number).HasValue", "existence")]
    [InlineData("string.IsNullOrEmpty(text)", "existence")]
    [InlineData("list.Any()", "existence")]
    [InlineData("System.IO.File.Exists(text)", "existence")]
    [InlineData("list.Exists(x => x > 3)", "containment")]
    [InlineData("list.Any(x => x > 3)", "containment")]
    [InlineData("text.Contains(\"a\")", "containment")]
    [InlineData("list.All(x => x > 0)", "containment")]
    [InlineData("thing is string", "type")]
    [InlineData("thing is string found", "type")]
    [InlineData("thing is string { Length: 3 }", "value")]
    [InlineData("typeof(object).IsAssignableFrom(typeof(string))", "type")]
    [InlineData("flag == false", "boolean")]
    [InlineData("(number == 3) == true", "value")]
    [InlineData("flag && number == 3", "value")]
    [InlineData("thing == null || flag", "boolean")]
    [InlineData("bool.Parse(text)", "boolean")]
    public void Condition_CountsAsWhatItAsks(string condition, string kind)
    {
        var expected = kind + "=1";
        Assert.Equal(expected, Count($"Assert.True({condition});").Describe());
        Assert.Equal(expected, Count($"Assert.False({condition});").Describe());
        Assert.Equal(expected, Count($"Assert.Equal(true, {condition});").Describe());
        Assert.Equal(expected, Count($"Assert.IsTrue({condition});", MSTest).Describe());
        Assert.Equal(expected, Count($"Assert.That({condition});", NUnit).Describe());
        Assert.Equal(expected, Count($"Assert.That({condition}, Is.True);", NUnit).Describe());
        Assert.Equal(expected, Count($"({condition}).Should().BeTrue();", Fluent).Describe());
        Assert.Equal(expected, Count($"({condition}).ShouldBeTrue();", Shouldly).Describe());
    }

    [Theory]
    [InlineData("Assert.True(true);", "Xunit")]
    [InlineData("Assert.False(false);", "Xunit")]
    [InlineData("Assert.Equal(1, 1);", "Xunit")]
    [InlineData("Assert.NotEqual(1, 2);", "Xunit")]
    [InlineData("Assert.Equal(true, true);", "Xunit")]
    [InlineData("Assert.IsTrue(true);", MSTest)]
    [InlineData("Assert.That(true);", NUnit)]
    [InlineData("Assert.That(true, Is.True);", NUnit)]
    [InlineData("Assert.That(1, Is.EqualTo(1));", NUnit)]
    [InlineData("Assert.That(1, Is.Not.EqualTo(2));", NUnit)]
    [InlineData("true.Should().BeTrue();", Fluent)]
    [InlineData("1.Should().Be(1);", Fluent)]
    [InlineData("1.ShouldBe(1);", Shouldly)]
    public void AssertionThatCannotFail_LeavesTheLabelAtNone(string body, string usings)
    {
        Check(AssertionSample.Compile(body, usings), "always_true=1", AssertionStrength.W1);
    }

    [Theory]
    [InlineData("try { number.ToString(); Assert.Fail(\"x\"); } catch (Exception) { }", "error=1")]
    [InlineData("try { number.ToString(); Assert.True(false); } catch (Exception) { }", "error=1")]
    [InlineData("try { number.ToString(); } catch (Exception) { Assert.Fail(\"x\"); }", "unknown=1")]
    [InlineData("try { number.ToString(); } finally { Assert.Fail(\"x\"); }", "unknown=1")]
    [InlineData("try { if (flag) Assert.Fail(\"x\"); } catch (Exception) { }", "unknown=1")]
    [InlineData("Assert.True(false);", "unknown=1")]
    public void Fail_ExpectsAnErrorOnlyInATry(string body, string counts)
    {
        Assert.Equal(counts, Count(body).Describe());
    }

    [Theory]
    [InlineData("[ExpectedException(typeof(Exception))] public void Case() { }", "error=1")]
    [InlineData("[TestCase(1, ExpectedResult = 2)] public int Case(int x) => x + 1;", "value=1")]
    [InlineData("[TestCase(1, ExpectedResult = true)] public bool Case(int x) => x > 0;", "boolean=1")]
    [InlineData("[TestCaseSource(nameof(text))] public int Case(int x) => x + 1;", "unknown=1")]
    [InlineData("[Test] public Task Case() => Task.CompletedTask;", "")]
    public void AttributesAndSignature_Count(string member, string counts)
    {
        const string attributes = """
                                  public class TestAttribute : Attribute;
                                  public class TestCaseSourceAttribute(string name) : Attribute;
                                  public class ExpectedExceptionAttribute(Type type) : Attribute;
                                  public class TestCaseAttribute(int x) : Attribute
                                  {
                                      public object? ExpectedResult { get; set; }
                                  }
                                  """;
        var sample = AssertionSample.Compile("", members: member, types: attributes);
        Assert.Equal(counts, Analyzer().Analyze(sample.Method("Case"), sample.Model).Describe());
    }

    [Fact]
    public void Helper_CountsForEachCall()
    {
        var counts = Count(
            "Check(3); Check(4); Assert.NotNull(thing);",
            members: "private void Check(int expected) { Assert.Equal(expected, number); }");

        Assert.Equal("existence=1;value=2", counts.Describe());
        Assert.Equal(2, counts.InHelpers);
    }

    [Fact]
    public void Helper_IsFollowedOneStepOnly()
    {
        Assert.Equal("", Count(
            "First();",
            members: "private void First() => Second(); private void Second() => Assert.Equal(3, number);").Describe());
    }

    [Fact]
    public void Helper_InAnAssertClassCountsWhatItChecks()
    {
        const string types = """
                             public static class MoreAssert
                             {
                                 public static void Three(int actual) => Assert.Equal(3, actual);
                                 public static void Odd(int actual) { if (actual % 2 == 0) throw new Exception(); }
                             }
                             """;
        Assert.Equal("value=1;unknown=1", Count("MoreAssert.Three(number); MoreAssert.Odd(number);", types: types)
            .Describe());
    }

    [Fact]
    public void LocalFunction_CountsOnce()
    {
        var counts = Count("void Check() => Assert.Equal(3, number); Check(); Check();");
        Assert.Equal("value=1", counts.Describe());
        Assert.Equal(0, counts.InHelpers);
    }

    [Fact]
    public void ProjectAssertion_CountsWithItsListedKind()
    {
        var config = new TestingConfig
        {
            ProjectAssertions = { ["owner/repo"] = new() { ["ShouldBeFine"] = AssertionKind.Value } }
        };
        var catalog = new AssertionPatternCatalog(ProjectAssertionList.ForRepository(config, "owner", "repo"));
        var sample = AssertionSample.Compile(
            "ShouldBeFine(number);",
            members: "private void ShouldBeFine(int x) { }");

        Assert.Equal("value=1",
            new AssertionStrengthAnalyzer(catalog).Analyze(sample.Test, sample.Model).Describe());
    }

    [Theory]
    [InlineData("[Fact] public void Case() { Assert.Equal(3, Missing.Call()); }")]
    [InlineData("using Xunit; public class T { [Fact] public void Case() { Assert.Equal(3, Missing.Call()); } }")]
    [InlineData("public class T { [Fact] public void Case() => Check(2); void Check(int x) => Assert.Equal(3, x); }")]
    [InlineData("[Fact] public void Case() { Missing.Call().Should().Be(3); }")]
    [InlineData("[Fact] public void Case() { Assert.True(Missing.Call() == 3); }")]
    // Cut off in the middle, as an answer that ran out of tokens is.
    [InlineData("[Fact] public void Case() { Assert.Equal(3, Missing.Call()); var x = ")]
    public void Text_IsEnoughWithoutAProject(string code)
    {
        var counts = Analyzer().AnalyzeText(code, "Case");
        Assert.NotNull(counts);
        Assert.Equal("value=1", counts.Describe());
    }

    [Fact]
    public void Text_WithoutTheTestIsNotMeasured()
    {
        Assert.Null(Analyzer().AnalyzeText("I can't write this test.", "Case"));
    }

    [Fact]
    public void Sum_GivesTheLabelOfAllTestsTogether()
    {
        var counts = Count("Assert.Equal(3, number);") + Count("Assert.Contains(3, list);");
        Assert.Equal(2, counts.Total);
        Assert.Equal(AssertionStrength.S3, counts.Strength);
    }

    [Fact]
    public void Sum_WithoutTestsIsNotMeasured()
    {
        Assert.Null(TestAssertions.Sum([]));
    }

    private static AssertionStrengthAnalyzer Analyzer() => new(AssertionPatternCatalog.Shared);

    private static AssertionCounts Count(string body, string usings = "Xunit", string members = "", string types = "")
    {
        var sample = AssertionSample.Compile(body, usings, members, types);
        return Analyzer().Analyze(sample.Test, sample.Model);
    }

    private static void Check(AssertionSample sample, string counts, AssertionStrength strength)
    {
        var actual = Analyzer().Analyze(sample.Test, sample.Model);
        Assert.Equal(counts, actual.Describe());
        Assert.Equal(strength, actual.Strength);
    }
}
