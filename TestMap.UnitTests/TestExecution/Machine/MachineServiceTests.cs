using TestMap.App;
using TestMap.Models;
using TestMap.Models.Configuration;
using TestMap.Services.TestExecution.Machine;
using TestMap.UnitTests.TestExecution.Images;

namespace TestMap.UnitTests.TestExecution.Machine;

public sealed class MachineServiceTests : IDisposable
{
    private readonly string _output = Directory.CreateTempSubdirectory("testmap-machine-").FullName;
    private readonly FakeDocker _docker = new();
    private readonly MachineGate _gate = new();
    private readonly TestMapConfig _config = new();

    public MachineServiceTests()
    {
        _config.RuntimeConfig.FilePaths.OutputDirPath = _output;
    }

    public void Dispose()
    {
        Directory.Delete(_output, true);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("desktop-linux", MachineWork.Mutation, "--cpuset-cpus 2-8 --cpus 7 --memory 19600m")]
    [InlineData("desktop-linux", MachineWork.Build, "--cpuset-cpus 2-8 --cpus 4 --memory 19600m")]
    [InlineData("desktop-linux", MachineWork.Agent, "--cpuset-cpus 9-11 --cpus 2 --memory 8400m")]
    [InlineData("desktop-windows", MachineWork.Mutation, "--cpus 7 --memory 19600m")]
    public async Task Enter_GivesTheLimitsToDocker(string dockerContext, MachineWork work, string expected)
    {
        await using var lease = await Service("name").EnterAsync(dockerContext, work, "run", "step");

        Assert.Equal(expected, string.Join(' ', lease.Arguments));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task EveryTurn_IsWrittenDown_WithWhatRanBesideIt()
    {
        var first = Service("one");
        var second = Service("two");
        var mutation = await first.EnterAsync("desktop-linux", MachineWork.Mutation, "baseline_1", "mutation");
        var agent = await second.EnterAsync("desktop-linux", MachineWork.Agent, "attempt_2", "codex");
        var build = second.EnterAsync("desktop-linux", MachineWork.Build, "attempt_3", "build");
        await mutation.DisposeAsync();
        await agent.DisposeAsync();
        await (await build).DisposeAsync();

        var rows = await File.ReadAllLinesAsync(Path.Combine(_output, MachineService.FileName));

        Assert.Equal(4, rows.Length);
        Assert.StartsWith("started_at_utc,", rows[0]);
        Assert.Contains(",owner/one,commit,baseline_1,mutation,mutation,7,2-8,19600,", rows[1]);
        Assert.EndsWith(",owner/two:codex", rows[1]);
        Assert.Contains(",owner/two,commit,attempt_2,codex,agent,2,9-11,8400,,", rows[2]);
        Assert.Contains(",attempt_3,build,build,4,2-8,", rows[3]);
        Assert.Equal(TimeSpan.Zero, Round(first.Waited));
        Assert.True(second.Waited > TimeSpan.Zero);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task WhenDockerSaysNothing_TheReasonIsNamed()
    {
        _docker.Machine = "";

        var problem = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Service("name").EnterAsync("desktop-linux", MachineWork.Build, "run", "step"));

        Assert.Contains("how many processors", problem.Message);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Durations_LeaveOutTheWaiting()
    {
        var waited = TimeSpan.FromHours(1);
        var stopwatch = new WorkStopwatch(() => waited);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromMinutes(1));

        waited += TimeSpan.FromHours(2);
        stopwatch.Stop();
        waited += TimeSpan.FromHours(3);

        Assert.Equal(TimeSpan.Zero, stopwatch.Elapsed);
    }

    private static TimeSpan Round(TimeSpan time)
    {
        return TimeSpan.FromSeconds(Math.Round(time.TotalSeconds));
    }

    private MachineService Service(string name)
    {
        var project = new ProjectModel($"https://github.com/owner/{name}", "owner", name, config: _config) { Commit = "commit" };
        return new MachineService(new ProjectContext(project), _docker, _gate);
    }
}
