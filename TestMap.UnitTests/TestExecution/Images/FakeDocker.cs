using System.Formats.Tar;
using TestMap.Services.TestExecution;
using TestMap.Services.TestExecution.Images;

namespace TestMap.UnitTests.TestExecution.Images;

/// <summary>A stand-in for Docker that remembers every command and hands out results like the runner's.</summary>
internal sealed class FakeDocker : IDockerCli
{
    public const string SharedImage = "testmap4/validation-sdk-all:latest";

    private string _runId = string.Empty;
    private int _built;

    /// <summary>The images of repositories on this machine: the id of each name.</summary>
    public Dictionary<string, string> Images { get; } = [];

    /// <summary>When every one of them was made.</summary>
    public string CreatedAt { get; set; } = "2026-12-29 14:12:01 +0000 UTC";

    public Dictionary<string, string> CreatedAtOf { get; } = [];

    /// <summary>The label of the shared image.</summary>
    public string Tools { get; set; } = "stryker 1";

    /// <summary>What <c>docker history</c> says, with the newest layer first.</summary>
    public string History { get; set; } = "5\tCOPY tools\n20\tRUN build\n0\tENV DOTNET_ROOT=/usr/share/dotnet\n900\tCOPY /dotnet\n";

    /// <summary>What an archive for <c>docker load</c> holds, by name.</summary>
    public Dictionary<string, string> Loads { get; } = [];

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
                if (Stages[^1] == FailingStage) return Result(1, "", "#9 building\n#9 0.800   error NU1: x\n");
                if (arguments.Contains("--tag")) Images[After(arguments, "--tag")] = $"sha256:id{++_built}";
                return Result(0);
            case "image" when arguments[3] == "inspect" && arguments[^1] == SharedImage:
                if (!HasTools) return Result(1);
                return Result(0, arguments[5].Contains("Labels", StringComparison.Ordinal) ? $"{Tools}\n" : "sha256:tools\n");
            case "image" when arguments[3] == "inspect":
                return Images.TryGetValue(arguments[^1], out var id) ? Result(0, $"{id}\n") : Result(1);
            case "image" when arguments[3] == "ls":
                return Result(0, string.Concat(Images.Select(x => $"{x.Key}\t{x.Value}\t{CreatedAtOf.GetValueOrDefault(x.Key, CreatedAt)}\n")));
            case "image" when arguments[3] == "rm":
                return Images.Remove(arguments[^1]) ? Result(0) : Result(1, "", "No such image");
            case "image" when arguments[3] == "load":
                foreach (var (name, loaded) in Loads) Images[name] = loaded;
                return Result(0);
            case "image" when arguments[3] == "save":
                File.WriteAllText(After(arguments, "--output"), "archive");
                return Result(0);
            case "tag":
                Images[arguments[4]] = Images[arguments[3]];
                return Result(0);
            case "history":
                return Result(0, History);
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
