using TestMap.Models.Code;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Services.StaticAnalysis.Enrichment;

namespace TestMap.UnitTests.StaticAnalysis;

[Trait("Category", "Unit")]
public sealed class TestSmellServiceTests
{
    /// <summary>A smell of a whole class only has a position. Without its type, two files with one on the same line would share a row.</summary>
    [Theory]
    [InlineData(4, null)]
    [InlineData(5, 1)]
    [InlineData(12, 2)]
    [InlineData(30, 1)]
    [InlineData(51, null)]
    public void FindTypeAt_GivesTheInnermostTypeOfTheLine(int line, int? expected)
    {
        ObjectEntity[] types =
        [
            new() { Id = 1, Location = new Location(5, 0, 50, 1) },
            new() { Id = 2, Location = new Location(10, 4, 20, 5) }
        ];

        Assert.Equal(expected, TestSmellService.FindTypeAt(types, line));
    }
}
