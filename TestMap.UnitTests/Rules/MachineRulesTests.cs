using TestMap.Models.Configuration.Runtime;
using TestMap.Rules;

namespace TestMap.UnitTests.Rules;

public sealed class MachineRulesTests
{
    /// <summary>The examples are a small cloud machine, a laptop, and a large server.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(4, 16868, "1-2", 2, 1, 2, "3", 1)]
    [InlineData(12, 32500, "2-8", 7, 1, 4, "9-11", 1)]
    [InlineData(32, 128900, "2-21", 20, 5, 4, "22-31", 5)]
    public void Divide_GivesEveryProcessorToOnePart(
        int processors, int memory, string mutationSet, int mutation, int builds, int perBuild, string agentSet, int agents)
    {
        var shares = MachineRules.Divide(new MachineSize(processors, memory), new MachineConfig());

        Assert.Equal(mutationSet, shares.Mutation.ProcessorSet);
        Assert.Equal(mutation, shares.Mutation.Processors);
        Assert.Equal(builds, shares.BuildsAtOnce);
        Assert.Equal(perBuild, shares.Build.Processors);
        Assert.Equal(mutationSet, shares.Build.ProcessorSet);
        Assert.Equal(agentSet, shares.Agent!.ProcessorSet);
        Assert.Equal(agents, shares.AgentsAtOnce);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(1, 2000)]
    [InlineData(2, 4000)]
    [InlineData(3, 7900)]
    [InlineData(8, 16000)]
    [InlineData(12, 32500)]
    [InlineData(64, 256000)]
    public void Divide_NeverPromisesMoreThanThereIs(int processors, int memory)
    {
        foreach (var agents in new int?[] { null, 0, 1, 500 })
        {
            var shares = MachineRules.Divide(new MachineSize(processors, memory), new MachineConfig { AgentProcessors = agents });

            var ofAgents = (shares.Agent?.MemoryMb ?? 0) * shares.AgentsAtOnce;
            Assert.InRange(shares.Mutation.Processors, 1, processors);
            Assert.InRange(shares.Build.Processors * shares.BuildsAtOnce, 1, shares.Mutation.Processors);
            Assert.InRange(shares.Mutation.MemoryMb + ofAgents, 1, memory);
            Assert.InRange(shares.Build.MemoryMb * shares.BuildsAtOnce + ofAgents, 1, memory);
            Assert.InRange(shares.Mutation.FirstProcessor + shares.Mutation.ProcessorSpan, 1, processors);
            if (shares.Agent == null) continue;
            Assert.Equal(shares.Mutation.FirstProcessor + shares.Mutation.ProcessorSpan, shares.Agent.FirstProcessor);
            Assert.Equal(processors, shares.Agent.FirstProcessor + shares.Agent.ProcessorSpan);
            Assert.True(shares.AgentsAtOnce >= 1);
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Divide_WithoutProcessorsForAgents_CountsThemAsBuilds()
    {
        var shares = MachineRules.Divide(new MachineSize(12, 32500), new MachineConfig { AgentProcessors = 0 });

        Assert.Null(shares.Agent);
        Assert.Equal("2-11", shares.Mutation.ProcessorSet);
    }

    /// <summary>Docker's size moves by some megabytes, and the limits are a part of what a study is measured with.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Divide_WithAFewMegabytesMoreOrLess_IsTheSame()
    {
        Assert.Equal(
            MachineRules.Divide(new MachineSize(12, 32100), new MachineConfig()),
            MachineRules.Divide(new MachineSize(12, 32900), new MachineConfig()));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(0, 2, null)]
    [InlineData(4, 0, null)]
    [InlineData(4, 2, -1)]
    public void Divide_WithASettingThatCantBe_SaysSo(int perBuild, int perAgent, int? agents)
    {
        var config = new MachineConfig { ProcessorsPerBuild = perBuild, ProcessorsPerAgent = perAgent, AgentProcessors = agents };

        Assert.Throws<InvalidOperationException>(() => MachineRules.Divide(new MachineSize(12, 32500), config));
    }
}
