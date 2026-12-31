using TestMap.Models.Configuration.Testing;
using TestMap.Models.Testing;
using TestMap.Services.StaticAnalysis.Assertions;

namespace TestMap.UnitTests.StaticAnalysis.Assertions;

/// <summary>
/// Small samples for each framework with the assertions they hold, as "Framework:Kind" in the order they are
/// written. They need no Docker and no database.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AssertionKindTests
{
    private const string Fluent = "FluentAssertions FluentAssertions.Extensions FluentAssertions.Execution";
    private const string Awesome = "AwesomeAssertions";
    private const string NUnit = "NUnit.Framework";
    private const string MSTest = "Microsoft.VisualStudio.TestTools.UnitTesting";

    [Theory]
    [InlineData("Assert.NotNull(thing);", "Existence")]
    [InlineData("Assert.NotEmpty(list);", "Existence")]
    [InlineData("Assert.True(flag);", "Boolean")]
    [InlineData("Assert.Equal(3, number);", "Value")]
    [InlineData("Assert.InRange(number, 1, 5);", "Value")]
    [InlineData("Assert.Throws<Exception>(() => { });", "Error")]
    [InlineData("Assert.Contains(3, list);", "Containment")]
    [InlineData("Assert.Single(list);", "Containment")]
    [InlineData("Assert.Empty(list);", "Containment")]
    [InlineData("Assert.IsType<string>(thing);", "Type")]
    [InlineData("Assert.Raises<EventArgs>((EventHandler<EventArgs> h) => { }, h => { }, () => { });", "Unknown")]
    [InlineData("Assert.Fail(\"x\");", "Unknown")]
    [InlineData("Assert.Equal(null, thing);", "Existence")]
    [InlineData("Assert.Equal((object?)null, thing);", "Existence")]
    [InlineData("Assert.Equal(true, flag);", "Boolean")]
    // A group isn't an assertion. What stands inside it is.
    [InlineData("Assert.Multiple(() => Assert.Equal(3, number), () => Assert.NotNull(thing));", "Value Existence")]
    // Contains here belongs to the text, not to an assertion.
    [InlineData("Assert.True(text.Contains(\"a\"));", "Boolean")]
    public void XUnit(string body, string expected) => Check(body, "Xunit", "xUnit", expected);

    [Theory]
    [InlineData("Assert.AreEqual(3, number);", "Value")]
    [InlineData("Assert.Greater(number, 1);", "Value")]
    [InlineData("Assert.Catch<Exception>(() => { });", "Error")]
    [InlineData("Assert.DoesNotThrow(() => { });", "Existence")]
    [InlineData("StringAssert.Contains(\"a\", text);", "Containment")]
    [InlineData("CollectionAssert.AllItemsAreUnique(list);", "Containment")]
    [InlineData("Assert.Multiple(() => { Assert.AreEqual(3, number); });", "Value")]
    [InlineData("Assert.Pass();", "")]
    [InlineData("Assert.Ignore(\"later\");", "")]
    [InlineData("Assert.That(flag);", "Boolean")]
    [InlineData("Assert.That(flag, \"it holds\");", "Boolean")]
    [InlineData("Assert.That(flag, text);", "Boolean")]
    [InlineData("Assert.That(flag, Is.True);", "Boolean")]
    [InlineData("Assert.That(thing, Is.Null);", "Existence")]
    [InlineData("Assert.That(thing, Is.Not.Null);", "Existence")]
    [InlineData("Assert.That(list, Is.Empty);", "Containment")]
    [InlineData("Assert.That(list, Is.Not.Empty);", "Existence")]
    [InlineData("Assert.That(number, Is.EqualTo(3).Within(1), \"close\");", "Value")]
    [InlineData("Assert.That(number, Is.Not.EqualTo(3));", "Value")]
    [InlineData("Assert.That(number, NUnit.Framework.Is.EqualTo(3));", "Value")]
    [InlineData("Assert.That(thing, Is.EqualTo(null));", "Existence")]
    [InlineData("Assert.That(flag, Is.EqualTo(true));", "Boolean")]
    [InlineData("Assert.That(thing, Is.Not.Null.And.EqualTo(3));", "Value")]
    [InlineData("Assert.That(thing, Is.InstanceOf<string>() & Is.GreaterThan(3));", "Value")]
    [InlineData("Assert.That(thing, Is.TypeOf<string>());", "Type")]
    [InlineData("Assert.That(text, Does.Contain(\"a\"));", "Containment")]
    [InlineData("Assert.That(list, Has.Member(3));", "Containment")]
    [InlineData("Assert.That(list, Has.Some.EqualTo(3));", "Containment")]
    [InlineData("Assert.That(list, Has.Count.EqualTo(3));", "Value")]
    [InlineData("Assert.That(text, Has.Property(\"Length\"));", "Existence")]
    [InlineData("Assert.That(text, Has.Property(\"Length\").EqualTo(3));", "Value")]
    [InlineData("Assert.That(() => { }, Throws.TypeOf<Exception>());", "Error")]
    [InlineData("Assert.That(() => { }, Throws.Nothing);", "Existence")]
    [InlineData("var constraint = Is.EqualTo(3); Assert.That(number, constraint);", "Unknown")]
    public void NUnitAssertions(string body, string expected) => Check(body, NUnit, "NUnit", expected);

    [Theory]
    [InlineData("Assert.IsNotNull(thing);", "Existence")]
    [InlineData("Assert.IsTrue(flag);", "Boolean")]
    [InlineData("Assert.AreEqual(3, number, \"three\");", "Value")]
    [InlineData("Assert.HasCount(3, list);", "Value")]
    [InlineData("Assert.ThrowsException<Exception>(() => { });", "Error")]
    [InlineData("StringAssert.StartsWith(text, \"a\");", "Containment")]
    [InlineData("Assert.IsInstanceOfType(thing, typeof(string));", "Type")]
    [InlineData("Assert.Inconclusive();", "")]
    public void MSTestAssertions(string body, string expected) => Check(body, MSTest, "MSTest", expected);

    [Theory]
    [InlineData("number.Should().Be(3);", "Value")]
    [InlineData("thing.Should().Be(null);", "Existence")]
    [InlineData("flag.Should().Be(true, \"it holds\");", "Boolean")]
    [InlineData("flag.Should().BeTrue();", "Boolean")]
    [InlineData("thing.Should().NotBeNull().And.Be(3);", "Existence Value")]
    [InlineData("thing.Should().HaveValue();", "Existence")]
    [InlineData("thing.Should().HaveValue(3);", "Value")]
    [InlineData("list.Should().HaveCount(3).And.Contain(1);", "Value Containment")]
    [InlineData("thing.Should().BeOfType<string>();", "Type")]
    [InlineData("typeof(string).Should().BeSealed();", "Unknown")]
    [InlineData("Action act = () => { }; act.Should().Throw<Exception>().WithMessage(\"x\");", "Error Error")]
    [InlineData("FluentActions.Invoking(() => { }).Should().NotThrow();", "Existence")]
    // Options, time spans, the scope and the first half of a range check nothing themselves.
    [InlineData("thing.Should().BeEquivalentTo(text, options => options.Excluding(\"Id\"));", "Value")]
    [InlineData("DateTime.Now.Should().BeLessThan(5.Seconds()).Before(DateTime.Now);", "Value")]
    [InlineData("using (var scope = new AssertionScope()) { scope.AddReportable(\"a\", \"b\"); number.Should().Be(3); }",
        "Value")]
    public void FluentAssertions(string body, string expected) => Check(body, Fluent, "FluentAssertions", expected);

    /// <summary>x.Should().Be(3) was two assertions of an unknown framework (#66).</summary>
    [Fact]
    public void AwesomeAssertions_CountLikeFluentAssertions()
    {
        Check("number.Should().Be(3);", Awesome, "AwesomeAssertions", "Value");
    }

    [Theory]
    [InlineData("number.ShouldBe(3);", "Value")]
    [InlineData("flag.ShouldBe(true);", "Boolean")]
    [InlineData("flag.ShouldBeTrue();", "Boolean")]
    [InlineData("thing.ShouldNotBeNull();", "Existence")]
    [InlineData("text.ShouldContain(\"a\");", "Containment")]
    [InlineData("thing.ShouldBeOfType<string>();", "Type")]
    [InlineData("text.ShouldMatchApproved();", "Snapshot")]
    [InlineData("Should.Throw<Exception>(() => { });", "Error")]
    [InlineData("thing.ShouldSatisfyAllConditions(() => number.ShouldBe(3), () => thing.ShouldNotBeNull());",
        "Value Existence")]
    public void ShouldlyAssertions(string body, string expected) => Check(body, "Shouldly", "Shouldly", expected);

    [Theory]
    [InlineData("Moq", "var mock = new Mock<IDisposable>(); mock.Setup(x => x.Dispose()); mock.Verifiable();", "")]
    [InlineData("Moq", "var mock = new Mock<IDisposable>(); mock.Verify(x => x.Dispose());", "Moq:Mock")]
    [InlineData("Moq", "var mock = new Mock<IDisposable>(); mock.VerifyAll(); mock.VerifyNoOtherCalls();",
        "Moq:Mock Moq:Mock")]
    [InlineData("NSubstitute", "IDisposable mock = null!; mock.Received().Dispose();", "NSubstitute:Mock")]
    [InlineData("NSubstitute", "IDisposable mock = null!; mock.DidNotReceive().Dispose();", "NSubstitute:Mock")]
    [InlineData("NSubstitute", "IDisposable mock = null!; mock.ClearReceivedCalls();", "")]
    [InlineData("NSubstitute", "IDisposable mock = null!; Received.InOrder(() => mock.Dispose());", "NSubstitute:Mock")]
    [InlineData("FakeItEasy", "IDisposable mock = null!; A.CallTo(() => mock.Dispose()).MustHaveHappenedOnceExactly();",
        "FakeItEasy:Mock")]
    [InlineData("FakeItEasy", "IDisposable mock = null!; A.CallTo(() => mock.Dispose()).MustNotHaveHappened();",
        "FakeItEasy:Mock")]
    [InlineData("VerifyXunit", "Verifier.Verify(thing);", "Verify:Snapshot")]
    [InlineData("Snapshooter.Xunit", "Snapshot.Match(thing);", "Snapshooter:Snapshot")]
    public void MocksAndSnapshots(string library, string body, string expected)
    {
        Assert.Equal(expected, Read(AssertionSample.Compile(body, library), AssertionPatternCatalog.Shared));
    }

    /// <summary>Without its packages, a test still shows its assertions by the way they are written.</summary>
    [Theory]
    [InlineData("Assert.Equal(3, number); Assert.NotNull(thing);", "Value Existence")]
    [InlineData("Assert.That(number, Is.EqualTo(3));", "Value")]
    [InlineData("number.Should().NotBeNull().And.Be(3);", "Existence Value")]
    [InlineData("number.ShouldBe(3);", "Value")]
    [InlineData("DomainAssert.IsPaid(thing);", "Unknown")]
    [InlineData("text.Contains(\"a\"); list.Single(); helper.All(3);", "")]
    public void UnresolvedCalls(string body, string expected)
    {
        var sample = AssertionSample.Compile(body, usings: "", withLibraries: false);

        Assert.Equal(Prefix("LegacyOrCustom", expected), Read(sample, AssertionPatternCatalog.Shared));
    }

    private const string OwnAssertions = """
        public static class ResultExtensions { public static ResultAssertions Should(this Result result) => new(); }
        public class Result { }
        public class ResultAssertions
        {
            public void BeSuccess() { }
            public void BeSuccess(object value) { }
            public void BeFailure() { }
        }
        public static class Checks { public static void IsPaid(this Result result) { } }
        """;

    private const string OwnAssertionsBody =
        "var result = new Result(); result.Should().BeSuccess(); result.Should().BeSuccess(3); " +
        "result.Should().BeFailure(); result.IsPaid();";

    [Fact]
    public void OwnAssertions_WithoutAList_AreUnknown()
    {
        var sample = AssertionSample.Compile(OwnAssertionsBody, types: OwnAssertions);

        Assert.Equal(
            "LegacyOrCustom:Unknown LegacyOrCustom:Unknown LegacyOrCustom:Unknown",
            Read(sample, AssertionPatternCatalog.Shared));
    }

    /// <summary>The list also finds an assertion whose type doesn't look like one.</summary>
    [Fact]
    public void OwnAssertions_WithAList_GetTheirKind()
    {
        var sample = AssertionSample.Compile(OwnAssertionsBody, types: OwnAssertions);
        var catalog = new AssertionPatternCatalog(ProjectAssertionList.ForRepository(OwnConfig(), "Owner", "Repo"));

        Assert.Equal(
            "Project:Boolean Project:Value LegacyOrCustom:Unknown Project:Boolean",
            Read(sample, catalog));
    }

    [Fact]
    public void ProjectAssertions_CountOnlyForTheirRepository()
    {
        var list = ProjectAssertionList.ForRepository(OwnConfig(), "owner", "other");

        Assert.Null(list.Find("BeSuccess", 0));
        Assert.Equal("none", list.Checksum);
    }

    /// <summary>A saved collection is compared by it, so only what counts for the repository may change it.</summary>
    [Fact]
    public void Checksum_IsAboutTheEntriesAndNotTheirOrder()
    {
        string Of(params (string Method, AssertionKind Kind)[] entries)
        {
            var config = new TestingConfig { ProjectAssertions = { ["owner/repo"] = entries.ToDictionary(x => x.Method, x => x.Kind) } };
            return ProjectAssertionList.ForRepository(config, "owner", "repo").Checksum;
        }

        var checksum = Of(("Same", AssertionKind.Value), ("Is(value)", AssertionKind.Boolean));
        Assert.Matches("^[0-9a-f]{12}$", checksum);
        Assert.Equal(checksum, Of(("Is(value)", AssertionKind.Boolean), ("Same", AssertionKind.Value)));
        Assert.NotEqual(checksum, Of(("Is(value)", AssertionKind.Boolean), ("Same", AssertionKind.Type)));
        Assert.NotEqual(checksum, Of(("Is", AssertionKind.Boolean), ("Same", AssertionKind.Value)));
    }

    [Theory]
    [InlineData("owner/repo", "Be Success", "Be Success")]
    [InlineData("owner/repo", "BeSuccess(value", "BeSuccess(value")]
    [InlineData("repo", "BeSuccess", "isn't a repository like 'owner/name'")]
    public void ProjectAssertions_WithAMistake_AreRefused(string repository, string method, string message)
    {
        var config = new TestingConfig
        {
            ProjectAssertions = { [repository] = new() { [method] = AssertionKind.Value } }
        };

        var exception = Assert.Throws<InvalidOperationException>(() => ProjectAssertionList.Validate(config));

        Assert.Contains(message, exception.Message);
    }

    private static TestingConfig OwnConfig() => new()
    {
        ProjectAssertions =
        {
            ["owner/repo"] = new()
            {
                ["BeSuccess()"] = AssertionKind.Boolean,
                ["BeSuccess(value)"] = AssertionKind.Value,
                ["IsPaid"] = AssertionKind.Boolean
            }
        }
    };

    private static void Check(string body, string usings, string framework, string expected)
    {
        Assert.Equal(
            Prefix(framework, expected),
            Read(AssertionSample.Compile(body, usings), AssertionPatternCatalog.Shared));
    }

    private static string Prefix(string framework, string kinds)
    {
        return string.Join(
            ' ',
            kinds.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(kind => $"{framework}:{kind}"));
    }

    private static string Read(AssertionSample sample, AssertionPatternCatalog catalog)
    {
        return string.Join(
            ' ',
            sample.Calls()
                .Select(call => catalog.Match(call.Syntax, call.Symbol))
                .OfType<AssertionPatternMatch>()
                .Select(match => $"{match.Framework}:{match.Kind}"));
    }
}
