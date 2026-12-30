using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Experiment;
using TestMap.Models.Experiment;
using TestMap.Services.Experiment.Execution;
using TestMap.Services.TestGeneration.TargetSelection;

namespace TestMap.UnitTests.TestGeneration;

public sealed class CandidateCohortRandomizationTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public void BuildRandomOrderKey_SameSeedProducesStableOrder()
    {
        var identities = Identities(8);

        var first = Order(identities, seed: 1234);
        var second = Order(identities.AsEnumerable().Reverse(), seed: 1234);

        Assert.Equal(first, second);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void BuildRandomOrderKey_DifferentSeedProducesDifferentOrder()
    {
        var identities = Identities(8);

        Assert.NotEqual(Order(identities, seed: 1234), Order(identities, seed: 5678));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void BuildStableIdentity_IgnoresDatabaseMemberId()
    {
        // A re-mined database numbers members differently; the order must not move with it.
        var first = new CandidateMethod { MemberId = 10, MethodName = "Append", Signature = "public void Append(bool value)" };
        var second = new CandidateMethod { MemberId = 854, MethodName = "Append", Signature = "public void Append(bool value)" };
        const string docId = "M:Source.Builder.Append(System.Boolean)";

        Assert.Equal(
            MethodSelectionService.BuildRandomOrderKey(7, MethodSelectionService.BuildStableIdentity(docId, first)),
            MethodSelectionService.BuildRandomOrderKey(7, MethodSelectionService.BuildStableIdentity(docId, second)));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void BuildStableIdentity_WithoutDocumentationId_FallsBackToNameAndSignature()
    {
        var candidate = new CandidateMethod { MemberId = 3, MethodName = "Run", Signature = "public void Run()" };

        Assert.Equal("Run|public void Run()", MethodSelectionService.BuildStableIdentity("", candidate));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void BuildRandomOrderKey_LargerLimitSelectsSupersetOfSmallerLimit()
    {
        var order = Order(Identities(40), CandidateCohortConfig.DefaultRandomSeed);

        Assert.Equal(order.Take(5), order.Take(12).Take(5));
        Assert.Subset(order.Take(12).ToHashSet(), order.Take(5).ToHashSet());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void BuildRandomOrderKey_DroppingAnUnselectedCandidateKeepsTheSelection()
    {
        var identities = Identities(20);
        var order = Order(identities, seed: 99);
        var dropped = order.Last();

        var reordered = Order(identities.Where(x => x != dropped), seed: 99);

        Assert.Equal(order.Take(5), reordered.Take(5));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void PrepareConfiguration_DisabledCohort_RandomizesWithDefaultSeed()
    {
        var config = new ExperimentConfig();

        CandidateListService.PrepareConfiguration(config);

        Assert.True(config.CandidateCohort.Randomize);
        Assert.Equal(CandidateCohortConfig.DefaultRandomSeed, config.CandidateCohort.RandomSeed);
        Assert.Null(config.ExperimentSeriesId);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void PrepareConfiguration_CreateCohortWithoutSeed_UsesDefaultSeed()
    {
        var config = new ExperimentConfig
        {
            CandidateCohort = new CandidateCohortConfig { Id = "cohort-a", Mode = CandidateCohortMode.Create }
        };

        CandidateListService.PrepareConfiguration(config);

        Assert.Equal("cohort-a", config.ExperimentSeriesId);
        Assert.Equal(CandidateCohortConfig.DefaultRandomSeed, config.CandidateCohort.RandomSeed);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void PrepareConfiguration_ReuseCohort_LeavesTheOrderToTheList()
    {
        var config = new ExperimentConfig
        {
            CandidateCohort = new CandidateCohortConfig { Id = "cohort-a", Mode = CandidateCohortMode.Reuse }
        };

        CandidateListService.PrepareConfiguration(config);

        Assert.Null(config.CandidateCohort.RandomSeed);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void PrepareConfiguration_RandomizeDisabled_KeepsPriorityOrderWithoutSeed()
    {
        var config = new ExperimentConfig
        {
            CandidateCohort = new CandidateCohortConfig { Randomize = false }
        };

        CandidateListService.PrepareConfiguration(config);

        Assert.Null(config.CandidateCohort.RandomSeed);
    }

    private static List<string> Identities(int count)
    {
        return Enumerable.Range(1, count)
            .Select(id => $"M:Source.Type.Method{id}")
            .ToList();
    }

    private static List<string> Order(IEnumerable<string> identities, int seed)
    {
        return identities
            .OrderBy(identity => MethodSelectionService.BuildRandomOrderKey(seed, identity), StringComparer.Ordinal)
            .ToList();
    }
}
