using TestMap.Generation.Execution;

namespace TestMap.UnitTests.TestGeneration.Execution;

[Trait("Category", "Unit")]
public sealed class PatchReaderTests
{
    private const string Json = """{"testMethod": "[Fact]\npublic void Of() { }", "testMethodName": "Of"}""";

    [Theory]
    [InlineData(Json)]
    [InlineData("```json\n" + Json + "\n```")]
    [InlineData("Here it is:\n```json\n" + Json + "\n```")]
    [InlineData("```json\n" + Json + "\n```\nIt now uses a `new Price { Amount = 1 }`.")]
    [InlineData("I took `{ }` out.\n```json\n" + Json + "\n```\n")]
    public void TheJson_IsFoundInWhatIsAroundIt(string answer)
    {
        Assert.Equal("[Fact]\npublic void Of() { }", PatchReader.TryRead(answer)?.TestMethod);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[Fact]\npublic void Of() { }")]
    [InlineData("""{"testMethod": ""}""")]
    [InlineData("""{"testMethod": "cut off""")]
    public void AnythingElse_IsNoPatch(string answer)
    {
        Assert.Null(PatchReader.TryRead(answer));
    }
}
