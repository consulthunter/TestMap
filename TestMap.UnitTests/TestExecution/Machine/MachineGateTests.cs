using TestMap.Services.TestExecution.Machine;

namespace TestMap.UnitTests.TestExecution.Machine;

public sealed class MachineGateTests
{
    private readonly MachineGate _gate = new();

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Mutation_WaitsForBuilds_AndBuildsWaitForIt()
    {
        var build = await Enter(MachineWork.Build, "build 1", 2);
        var mutation = Enter(MachineWork.Mutation, "mutation");
        var laterBuild = Enter(MachineWork.Build, "build 2", 2);

        Assert.False(mutation.IsCompleted);
        Assert.False(laterBuild.IsCompleted);

        build.Leave();
        var running = await mutation;
        Assert.False(laterBuild.IsCompleted);

        running.Leave();
        await laterBuild;
        Assert.Empty(running.Beside);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Mutation_RunsOneAtATime_AlsoWhenItCameLater()
    {
        var first = await Enter(MachineWork.Mutation, "mutation 1");
        var build = Enter(MachineWork.Build, "build");
        var second = Enter(MachineWork.Mutation, "mutation 2");

        first.Leave();
        var running = await second;

        Assert.False(build.IsCompleted);
        running.Leave();
        await build;
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Agents_RunBesideEverything_AsManyAsThereIsRoomFor()
    {
        var mutation = await Enter(MachineWork.Mutation, "mutation");
        var agent = await Enter(MachineWork.Agent, "agent 1");
        var secondAgent = Enter(MachineWork.Agent, "agent 2");

        Assert.False(secondAgent.IsCompleted);
        mutation.Leave();
        Assert.Equal(["agent 1"], mutation.Beside);
        Assert.False(secondAgent.IsCompleted);
        agent.Leave();
        await secondAgent;
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Builds_RunSideBySide_UpToTheLimit()
    {
        var first = await Enter(MachineWork.Build, "build 1", 2);
        var second = await Enter(MachineWork.Build, "build 2", 2);
        var third = Enter(MachineWork.Build, "build 3", 2);

        Assert.False(third.IsCompleted);
        second.Leave();
        await third;
        first.Leave();
        Assert.Equal(["build 2", "build 3"], first.Beside);
    }

    /// <summary>Otherwise a mutation run that was cancelled would keep everything else waiting.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task ACancelledWait_LetsTheNextOneStart()
    {
        var build = await Enter(MachineWork.Build, "build 1", 2);
        using var cancellation = new CancellationTokenSource();
        var mutation = _gate.EnterAsync(MachineWork.Mutation, 1, "mutation", cancellation.Token);
        var next = Enter(MachineWork.Build, "build 2", 2);
        Assert.False(next.IsCompleted);

        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => mutation);
        await next;
        build.Leave();
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task LeavingTwice_GivesNobodyMoreRoom()
    {
        var first = await Enter(MachineWork.Build, "build 1");
        first.Leave();
        var second = await Enter(MachineWork.Build, "build 2");
        first.Leave();

        Assert.False(Enter(MachineWork.Build, "build 3").IsCompleted);
        second.Leave();
    }

    /// <summary>A lot of work of every kind, in any order: nothing ever runs beside mutation testing but agents.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task ManyAtOnce_KeepTheRules()
    {
        var random = new Random(7);
        var turns = new System.Collections.Concurrent.ConcurrentBag<MachineTurn>();
        await Task.WhenAll(Enumerable.Range(0, 120).Select(i => (i, Work: (MachineWork)random.Next(3), Pause: random.Next(4)))
            .Select(x => Task.Run(async () =>
            {
                var turn = await Enter(x.Work, $"{x.Work} {x.i}", x.Work == MachineWork.Build ? 3 : 2);
                turns.Add(turn);
                await Task.Delay(x.Pause);
                turn.Leave();
            })));

        Assert.Equal(120, turns.Count);
        Assert.All(turns.Where(x => x.Work == MachineWork.Mutation),
            x => Assert.All(x.Beside, y => Assert.StartsWith("Agent", y)));
    }

    private Task<MachineTurn> Enter(MachineWork work, string name, int atOnce = 1)
    {
        return _gate.EnterAsync(work, atOnce, name);
    }
}
