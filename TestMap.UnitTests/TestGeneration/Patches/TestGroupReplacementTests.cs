using TestMap.Generation;
using TestMap.Generation.Editing;
using TestMap.Generation.Execution;
using TestMap.Models.Configuration.Testing.Generation;

namespace TestMap.UnitTests.TestGeneration.Patches;

/// <summary>A group of tests becomes smaller, and not one other letter of the file changes.</summary>
[Trait("Category", "Unit")]
public sealed class TestGroupReplacementTests : IDisposable
{
    private const string One = "        /// <summary>The first.</summary>\n        [Fact]\n        public void One()\n        {\n            Assert.Equal(1,_odd);\n        }\n";
    private const string Two = "        [Fact] public void Two() { Assert.Equal(1, _odd); }\n";
    private const string Other = "        [Fact]\n        public void  Other() { }\n";
    private const string Three = "        // Says why.\n        [Theory, InlineData(1)]\n        public void Three(int x) { Assert.Equal(x, _odd); }\n";

    private const string Before =
        "using Xunit;\n\nnamespace App.Tests\n{\n    public class ProgramTests\n    {\n        private int  _odd =  1 ;\n\n" +
        One + "\n" + Two + "\n" + Other + "\n" + Three + "    }\n}\n";

    private const string Merged = "[Theory]\n[InlineData(1)]\n[InlineData(2)]\npublic void Merged(int x)\n{\n    Assert.True(x > 0);\n}";

    private const string MergedInFile =
        "        [Theory]\n        [InlineData(1)]\n        [InlineData(2)]\n        public void Merged(int x)\n        {\n            Assert.True(x > 0);\n        }\n";

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("testmap-group-");

    public void Dispose()
    {
        _folder.Delete(true);
    }

    [Fact]
    public void OneNewTest_GoesWhereTheFirstOneWas()
    {
        var after = Replace(new TestGroupPatch(["System.Linq"], [], [Merged]));

        Assert.Equal(
            Before.Replace("using Xunit;", "using Xunit;\nusing System.Linq;").Replace(One, MergedInFile).Replace(Two + "\n", "")
                .Replace("\n" + Three, ""),
            after);
    }

    [Fact]
    public void ATestThatIsRepeated_IsNotTouched()
    {
        var after = Replace(new TestGroupPatch(Tests: ["[Fact]\npublic void One()\n{\n    Assert.Equal(1,_odd);\n}"]));

        // Only the indentation differs, so the code of the answer takes its place, and the comment stays.
        Assert.Equal(Before.Replace(Two + "\n", "").Replace("\n" + Three, ""), after);
    }

    [Fact]
    public void AKeptTestAndANewOne_BothHaveTheirPlace()
    {
        var after = Replace(new TestGroupPatch(
            HelperMethodsToAdd: ["private static int Number() => 1;"],
            Tests: ["[Fact] public void Two() { Assert.Equal(Number(), _odd); }", Merged]));

        Assert.Equal(
            Before.Replace(One, MergedInFile + "\n        private static int Number() => 1;\n")
                .Replace(Two, "        [Fact] public void Two() { Assert.Equal(Number(), _odd); }\n").Replace("\n" + Three, ""),
            after);
    }

    [Fact]
    public void AnEmptyList_RemovesTheWholeGroup()
    {
        Assert.Equal(
            Before.Replace(One + "\n", "").Replace(Two + "\n", "").Replace("\n" + Three, ""), Replace(new TestGroupPatch(Tests: [])));
    }

    [Theory]
    [InlineData("One Two")]
    [InlineData("Two Three")]
    [InlineData("Three")]
    public void TheDeletion_TakesOutTheRedundantOnes(string redundant)
    {
        var file = Write(Before);
        var group = Group().Select(x => x with { CanGo = redundant.Split(' ').Contains(x.Name) }).ToList();

        Assert.Null(TestGroupReplacement.Remove(TestCandidate.In(_folder.FullName), group).Problem);

        var expected = Before;
        if (redundant.Contains("One")) expected = expected.Replace(One + "\n", "");
        if (redundant.Contains("Two")) expected = expected.Replace(Two + "\n", "");
        if (redundant.Contains("Three")) expected = expected.Replace("\n" + Three, "");
        Assert.Equal(expected, File.ReadAllText(file));
    }

    /// <summary>The two last tests of a class share the empty line between them.</summary>
    [Fact]
    public void TwoNeighborsAtTheEnd_GoWithoutTakingMore()
    {
        const string code = "class ProgramTests\n{\n    [Fact] public void Stays() { }\n\n    [Fact] public void A() { }\n\n    [Fact] public void B() { }\n}\n";
        var file = Write(code);

        TestGroupReplacement.Remove(
            TestCandidate.In(_folder.FullName), [new GroupedTest("A", 4, "", true), new GroupedTest("B", 6, "", true)]);

        Assert.Equal("class ProgramTests\n{\n    [Fact] public void Stays() { }\n\n}\n", File.ReadAllText(file));
    }

    [Fact]
    public void OfTwoOverloads_TheOneOfTheGroupGoes()
    {
        const string code = "class ProgramTests\n{\n    [Fact] public void A() { }\n    [Theory] public void A(int x) { }\n    #region More\n    [Fact] public void B() { }\n    #endregion\n}\n";
        var file = Write(code);

        TestGroupReplacement.Remove(
            TestCandidate.In(_folder.FullName), [new GroupedTest("A", 3, "", true), new GroupedTest("B", 5, "", true)]);

        Assert.Equal(
            "class ProgramTests\n{\n    [Fact] public void A() { }\n    #region More\n    #endregion\n}\n", File.ReadAllText(file));
    }

    [Theory]
    [InlineData("""{ "helperMethodsToAdd": [] }""", "MalformedTestMethod")]
    [InlineData("""{ "tests": ["int x"] }""", "MalformedTestMethod")]
    [InlineData("""{ "tests": ["public void New() { }"] }""", "MalformedTestMethod")]
    [InlineData("""{ "tests": ["[Fact] public void Other() { }"] }""", "DuplicateTest")]
    [InlineData("""{ "tests": [], "helperMethodsToAdd": ["int _odd;"] }""", "DuplicateHelper")]
    [InlineData("""{ "tests": [], "helperMethodsToAdd": ["nothing"] }""", "MalformedHelper")]
    [InlineData("""{ "tests": [], "usingsToAdd": ["a b c"] }""", "MalformedUsing")]
    [InlineData("I would remove them.", "MalformedTestMethod")]
    public async Task AnAnswerThatDoesNotFit_ChangesNothing(string answer, string outcome)
    {
        var file = Write(Before);
        var executor = new ReplaceTestGroupActionExecutor();

        var result = await executor.ExecuteAsync(
            TestCandidate.In(_folder.FullName), answer, "One", new TestToChange("g", "", "", Group()));

        Assert.Equal((false, outcome), (result.Success, result.PatchApplicationOutcome));
        Assert.NotEmpty(result.ErrorMessage!);
        Assert.Equal(Before, File.ReadAllText(file));
        Assert.Equal(TestActionExecutorMode.ReplaceTestGroup, executor.Mode);
    }

    [Fact]
    public void WindowsLineEnds_Stay()
    {
        var file = Write(Before.Replace("\n", "\r\n"));

        Assert.Null(TestGroupReplacement.Apply(TestCandidate.In(_folder.FullName), Group(), new TestGroupPatch(Tests: [Merged])).Problem);

        Assert.Equal(
            Before.Replace(One, MergedInFile).Replace(Two + "\n", "").Replace("\n" + Three, "").Replace("\n", "\r\n"),
            File.ReadAllText(file));
    }

    private static List<GroupedTest> Group()
    {
        var lines = Before.Split('\n').ToList();
        return [.. new[] { "One", "Two", "Three" }.Select(x =>
            new GroupedTest(x, lines.FindIndex(y => y.Contains($"public void {x}(")), "", false))];
    }

    private string Replace(TestGroupPatch patch)
    {
        var file = Write(Before);
        var replaced = TestGroupReplacement.Apply(TestCandidate.In(_folder.FullName), Group(), patch);
        Assert.Null(replaced.Problem);
        return File.ReadAllText(file);
    }

    private string Write(string text)
    {
        var file = Path.Combine(_folder.FullName, "tests", "ProgramTests.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        return file;
    }
}
