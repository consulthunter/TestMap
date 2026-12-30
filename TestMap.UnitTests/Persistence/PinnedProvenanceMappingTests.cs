using TestMap.Models.Experiment;
using TestMap.Persistence.Ef.Mapping.Experiment;

namespace TestMap.UnitTests.Persistence;

public sealed class PinnedProvenanceMappingTests
{
    [Fact]
    public void ExperimentRunMapping_RoundTripsPinnedProvenance()
    {
        var run = new ExperimentRun
        {
            TargetManifestSha256 = new string('c', 64), TargetSourceSha256 = new string('d', 64),
            WorkspaceIntegrityStatus = "VerifiedClean", ProvenancePolicyVersion = "pinned-target-v1"
        };
        var roundTrip = run.ToEntity().ToDomain();
        Assert.Equal(run.TargetManifestSha256, roundTrip.TargetManifestSha256);
        Assert.Equal(run.TargetSourceSha256, roundTrip.TargetSourceSha256);
        Assert.Equal("VerifiedClean", roundTrip.WorkspaceIntegrityStatus);
    }
}
