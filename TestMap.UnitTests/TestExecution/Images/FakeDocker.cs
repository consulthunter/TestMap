using System.Formats.Tar;
using TestMap.Services.TestExecution;
using TestMap.Services.TestExecution.Images;

namespace TestMap.UnitTests.TestExecution.Images;

/// <summary>A stand-in for Docker that remembers every command and hands out results like the runner's.</summary>
internal sealed class FakeDocker : IDockerCli
{
    private string _runId = string.Empty;

    public List<IReadOnlyList<string>> Calls { get; } = [];
    public List<string> Stages { get; } = [];
    public string? FailingStage { get; set; }
    public bool HasTools { get; set; } = true;
    public bool StartsContainers { get; set; } = true;
    public string Leftovers { get; set; } = string.Empty;

    /// <summary>
    /// The tests that each run finds, named by their method and arguments. One with an exclamation mark fails. Null
    /// leaves no results.
    /// </summary>
    public string[]?[] Runs { get; set; } = [["a"], ["a"], ["a"]];

    /// <summary>Whether each run leaves two results, as for a project whose first coverage collector finds nothing.</summary>
    public bool RunsTestsTwice { get; set; }

    /// <summary>Every command without the context.</summary>
    public List<string> Commands => Calls.Select(x => string.Join(" ", x.Skip(2))).ToList();

    public Task EnsureDockerContextReadyAsync(string context)
    {
        return Task.CompletedTask;
    }

    public async Task<ProcessExecutionResult> RunDockerAsync(IReadOnlyList<string> arguments, Stream? output = null)
    {
        Calls.Add(arguments);
        switch (arguments[2])
        {
            case "ps":
                return Result(0, Leftovers);
            case "build":
                Assert.True(File.Exists(Path.Combine(arguments[^1], "source.tar")));
                Stages.Add(After(arguments, "--target"));
                return Stages[^1] == FailingStage ? Result(1, "", "#9 building\n#9 0.800   error NU1: x\n") : Result(0);
            case "image" when arguments[3] == "inspect":
                return HasTools ? Result(0, "sha256:id\n") : Result(1);
            case "run":
                _runId = After(arguments, "--run-id");
                return StartsContainers ? Result(0) : Result(125, "", "no space");
            case "wait":
                return Result(0, "1\n");
            case "cp":
                return await CopyAsync(arguments[3], output!);
            default:
                return Result(0);
        }
    }

    private async Task<ProcessExecutionResult> CopyAsync(string source, Stream output)
    {
        if (source.EndsWith("/mutation", StringComparison.Ordinal))
        {
            await ContainerResultsTests.Archive(ContainerResultsTests.File(
                    $"mutation/A_{_runId}/reports/mutation-report.json",
                    """{ "schemaVersion": "1", "thresholds": {}, "projectRoot": "/app/project", "files": {} }"""))
                .CopyToAsync(output);
            return Result(0);
        }

        var number = source[source.IndexOf(':') - 1] - '0';
        if (Runs[number - 1] is not { } tests) return Result(1, "", "Could not find the file");
        var trx = ContainerResultsTests.Trx(tests
            .Select((x, i) => ($"{i}", "a.dll", x.TrimEnd('!'), x.EndsWith('!') ? "Failed" : "Passed", x.TrimEnd('!').Split('(')[0]))
            .ToArray());
        var files = new List<PaxTarEntry> { ContainerResultsTests.File($"coverage/run{number}.trx", trx) };
        if (RunsTestsTwice)
        {
            files.Add(ContainerResultsTests.File($"coverage/first{number}.trx", trx));
            files.Add(ContainerResultsTests.File(
                $"coverage/collection_{_runId}.json",
                ContainerResultsTests.Collection(("X", $"first{number}.trx"), ("Y", $"run{number}.trx"))));
        }

        await ContainerResultsTests.Archive([.. files]).CopyToAsync(output);
        return Result(0);
    }

    private static string After(IReadOnlyList<string> arguments, string option)
    {
        return arguments[arguments.ToList().IndexOf(option) + 1];
    }

    private static ProcessExecutionResult Result(int exitCode, string output = "", string error = "")
    {
        return new ProcessExecutionResult(exitCode, output, error);
    }
}
