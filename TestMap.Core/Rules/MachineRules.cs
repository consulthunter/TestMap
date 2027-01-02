using System.Globalization;
using TestMap.Models.Configuration.Runtime;

namespace TestMap.Rules;

/// <summary>What Docker may use on this machine.</summary>
public sealed record MachineSize(int Processors, int MemoryMb);

/// <summary>What one container may use.</summary>
/// <param name="FirstProcessor">The first of the processors that it may run on.</param>
/// <param name="ProcessorSpan">How many processors there are to run on, from the first one. Others use them too.</param>
/// <param name="Processors">How many of them it can keep busy.</param>
public sealed record ContainerLimits(int FirstProcessor, int ProcessorSpan, int Processors, int MemoryMb)
{
    /// <summary>As Docker reads it, such as <c>2-5</c>.</summary>
    public string ProcessorSet => ProcessorSpan == 1 ? $"{FirstProcessor}" : $"{FirstProcessor}-{FirstProcessor + ProcessorSpan - 1}";

    public override string ToString()
    {
        return string.Create(CultureInfo.InvariantCulture, $"{Processors} processors and {MemoryMb} MB");
    }
}

/// <summary>The parts that the machine is divided into.</summary>
/// <param name="Agent">Null when agents count as builds.</param>
public sealed record MachineShares(
    ContainerLimits Mutation, ContainerLimits Build, int BuildsAtOnce, ContainerLimits? Agent, int AgentsAtOnce);

/// <summary>What runs beside what, and with how much of the machine.</summary>
public static class MachineRules
{
    public const string MachineId = "machine";

    private const int MbPerGb = 1000;

    [Rule(RuleGroup.Environment, 18, MachineId, "What runs at the same time, and with how much of the machine?",
        Steps =
        [
            "**Kept back** for TestMap and Docker: one processor of up to four, otherwise two, and an eighth of the memory " +
            "(`KeepProcessors`, `KeepMemoryGb`).",
            "**Agents** get a third of the other processors for themselves, two for each agent (`AgentProcessors`, " +
            "`ProcessorsPerAgent`). Further agents wait before their attempt starts.",
            "**Mutation testing** gets all the rest, and runs alone: one run at a time over all repositories, with no build and no " +
            "test beside it. Its limits are the same for a baseline and every attempt, and also when no agent runs.",
            "**Builds, tests, coverage and the building of images** share that rest with each other, four processors for each " +
            "(`ProcessorsPerBuild`). None starts while mutation testing runs or waits.",
            "**Everything else** goes on meanwhile: clones, model calls, and reading the code."
        ],
        Notes =
        [
            "Stryker works out how long a mutant may take from a run of the unchanged tests. On a machine that gets busier " +
            "after that, a mutant that would have survived runs out of time, and that counts as detected.",
            "The memory is divided like the processors. Docker can't limit the building of an image, so that only takes its place.",
            "Time spent waiting counts for no time limit, and for no duration in the results.",
            "With `AgentProcessors` 0, an agent counts as a build. Mutation testing then waits for the longest attempt.",
            "Docker's whole size is counted in full gigabytes, so that a small difference after a restart changes nothing.",
            "Two runs of TestMap on one machine don't know of each other. Don't measure with two at once."
        ],
        Recorded = "`container-runs.csv` in the output folder: for each container its limits, how long it waited, and what ran " +
                   "beside it. The limits are part of what a study is [measured with](#collection)")]
    public static MachineShares Divide(MachineSize machine, MachineConfig config)
    {
        if (config.ProcessorsPerBuild < 1 || config.ProcessorsPerAgent < 1)
            throw new InvalidOperationException("ProcessorsPerBuild and ProcessorsPerAgent must be at least 1.");
        if (config is { KeepProcessors: < 0 } or { KeepMemoryGb: < 0 } or { AgentProcessors: < 0 })
            throw new InvalidOperationException("KeepProcessors, KeepMemoryGb and AgentProcessors can't be below 0.");

        var memory = machine.MemoryMb / MbPerGb * MbPerGb;
        var keep = config.KeepProcessors ?? (machine.Processors <= 4 ? 1 : 2);
        var left = Math.Max(1, machine.Processors - keep);
        var memoryLeft = Math.Max(MbPerGb, memory - (config.KeepMemoryGb * MbPerGb ?? memory / 8));
        var first = machine.Processors - left;

        // With one processor there is nothing to divide.
        var agents = left == 1 ? 0 : Math.Min(config.AgentProcessors ?? Math.Max(1, left / 3), left - 1);
        var rest = left - agents;
        var agentMemory = memoryLeft * agents / left;
        var restMemory = memoryLeft - agentMemory;

        var perBuild = Math.Min(config.ProcessorsPerBuild, rest);
        var builds = rest / perBuild;
        var perAgent = Math.Min(config.ProcessorsPerAgent, Math.Max(1, agents));
        var agentsAtOnce = agents / perAgent;
        return new MachineShares(
            new ContainerLimits(first, rest, rest, restMemory),
            new ContainerLimits(first, rest, perBuild, restMemory / builds),
            builds,
            agents == 0 ? null : new ContainerLimits(first + rest, agents, perAgent, agentMemory / agentsAtOnce),
            agentsAtOnce);
    }
}
