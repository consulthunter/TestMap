using TestMap.Services.TestExecution;

namespace TestMap.UnitTests.TestExecution;

public sealed class SharedImageStepsTests
{
    private static readonly DockerContainerIdentity Container = new("sample-testing", ["testmap.version=4"]);

    [Fact]
    [Trait("Category", "Unit")]
    public void CreateArguments_OnLinux_MountsTheCheckoutAndThePlan()
    {
        Assert.Equal(
            "run -d --pull never --cpus 4 --name sample-testing --label testmap.version=4 -v /repo:/app/project -v /steps:/app/testmap " +
            "image python3 /app/testmap/run.py tests-other tests-other-2",
            Create(DockerRuntimePathMapper.LinuxContextName, "/repo", "/steps", "host", "tests-other", "tests-other-2"));
    }

    /// <summary>The setting for the network is for Windows only.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("", "")]
    [InlineData("host", "--network host ")]
    public void CreateArguments_OnWindows_UsesItsPathsAndItsNetwork(string network, string expected)
    {
        Assert.Equal(
            @"run -d --pull never --cpus 4 --name sample-testing --label testmap.version=4 " + expected +
            @"-v D:\repo:C:\app\project -v D:\steps:C:\app\testmap image C:\Python312\python.exe C:\app\testmap\run.py build",
            Create(DockerRuntimePathMapper.WindowsContextName, @"D:\repo", @"D:\steps", network, "build"));
    }

    private static string Create(string context, string checkout, string steps, string network, string step, params string[] only)
    {
        return string.Join(' ', SharedImageSteps.CreateArguments(context, Container, checkout, steps, "image", network, ["--cpus", "4"], step, only));
    }
}
