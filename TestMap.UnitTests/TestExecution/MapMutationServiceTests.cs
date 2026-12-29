using TestMap.App;
using TestMap.Models;
using TestMap.Models.MutationTesting;
using TestMap.Services.TestExecution.Mapping;

namespace TestMap.UnitTests.TestExecution;

public sealed class MapMutationServiceTests
{
    /// <summary>One of four, and one of one: two of five, and not the average of 25 and 100.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Score_OfSeveralReports_CountsTheirMutantsTogether()
    {
        var service = new MapMutationService(new ProjectContext(new ProjectModel()), null!);
        var large = Report("Killed", "Survived", "Survived", "Survived", "Ignored");
        var small = Report("Killed");

        Assert.Equal(25, service.CalculateMutationScore(large), 6);
        Assert.Equal(40, service.CalculateMutationScore([large, small]), 6);
        Assert.Equal(0, service.CalculateMutationScore([]), 6);
    }

    private static StrykerMutationResults Report(params string[] statuses)
    {
        return new StrykerMutationResults
        {
            files = { ["a.cs"] = new StrykerFileResult { mutants = statuses.Select(x => new StrykerMutant { status = x }).ToList() } }
        };
    }
}
