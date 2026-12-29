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

    /// <summary>When an image got its name. Any other one got it long ago.</summary>
    public Dictionary<string, DateTimeOffset> NamedAt { get; } = [];

    /// <summary>The tools label of the images of repositories, by their id.</summary>
    public Dictionary<string, string> ToolsOf { get; } = [];

    /// <summary>The tools label of the shared image. Empty when it has none.</summary>
    public string Tools { get; set; } = "stryker 1";

    /// <summary>What <c>docker history</c> says, with the newest layer first.</summary>
    public string History { get; set; } = "5\tCOPY tools\n20\tRUN build\n0\tENV DOTNET_ROOT=/usr/share/dotnet\n900\tCOPY /dotnet\n";

    /// <summary>What the id of a loaded image is, when this Docker doesn't use the one in the archive.</summary>
    public string? LoadedId { get; set; }

    public List<IReadOnlyList<string>> Calls { get; } = [];
    public List<string> Stages { get; } = [];
    public string? FailingStage { get; set; }
    public bool HasTools { get; set; } = true;
    public bool StartsContainers { get; set; } = true;

    /// <summary>What Docker says when it won't remove an image.</summary>
    public string? Refuses { get; set; }

    public string Leftovers { get; set; } = string.Empty;

    /// <summary>
    /// The tests that each run finds, named by their method and arguments. One with an exclamation mark fails. Null
    /// leaves no results.
    /// </summary>
    public string[]?[] Runs { get; set; } = [["a"], ["a"], ["a"]];

    /// <summary>Whether each run leaves two results, as for a project whose first coverage collector finds nothing.</summary>
    public bool RunsTestsTwice { get; set; }

    /// <summary>Whether a run leaves coverage of the file <c>src/Widget.cs</c>.</summary>
    public bool HasCoverage { get; set; }

    /// <summary>Whether Stryker leaves a report.</summary>
    public bool HasMutationReport { get; set; } = true;

    /// <summary>When every container was made.</summary>
    public static readonly DateTimeOffset Created = new(2031, 2, 3, 4, 5, 6, 789, TimeSpan.Zero);

    /// <summary>What went into each container: the path, the content and the time of the file.</summary>
    public List<(string Container, string Path, string Content, DateTimeOffset Time)> CopiedIn { get; } = [];

    /// <summary>What a command in a waiting container gives back.</summary>
    public ProcessExecutionResult Exec { get; set; } = Result(0);

    /// <summary>Whether a waiting container is still there after its command.</summary>
    public bool IsRunning { get; set; } = true;

    /// <summary>Every command without the context.</summary>
    public List<string> Commands => Calls.Select(x => string.Join(" ", x.Skip(2))).ToList();

    public Task EnsureDockerContextReadyAsync(string context)
    {
        return Task.CompletedTask;
    }

    public async Task<ProcessExecutionResult> RunDockerAsync(
        IReadOnlyList<string> arguments, Stream? output = null, Stream? input = null)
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
                if (arguments.Contains("--tag"))
                {
                    var built = Images[After(arguments, "--tag")] = $"sha256:id{++_built}";
                    if (arguments.FirstOrDefault(x => x.StartsWith("testmap.tools=", StringComparison.Ordinal)) is { } label)
                        ToolsOf[built] = label.Split('=')[1];
                }

                return Result(0);
            case "image" when arguments[3] == "inspect" && arguments[^1] == SharedImage:
                if (!HasTools) return Result(1);
                return Result(0, arguments[5].Contains("Labels", StringComparison.Ordinal) ? $"{Tools}\n" : "sha256:tools\n");
            case "image" when arguments[3] == "inspect":
                if (!Images.TryGetValue(arguments[^1], out var id)) return Result(1);
                if (arguments[5].Contains("Labels", StringComparison.Ordinal))
                    return Result(0, ToolsOf.GetValueOrDefault(id, "<no value>") + "\n");
                return Result(0, arguments[5].Contains("LastTagTime", StringComparison.Ordinal)
                    ? $"\"{NamedAt.GetValueOrDefault(arguments[^1], DateTimeOffset.UnixEpoch):O}\"\n"
                    : $"{id}\n");
            case "image" when arguments[3] == "ls":
                return Result(0, string.Concat(Images.Select(x => $"{x.Key}\t{x.Value}\n")));
            case "image" when arguments[3] == "rm":
                if (Refuses != null) return Result(1, "", Refuses);
                return Images.Remove(arguments[^1]) ? Result(0) : Result(1, "", "No such image");
            case "image" when arguments[3] == "load":
                // Like Docker, it takes every name that it finds.
                foreach (var (name, loaded) in SavedArchive.NamesIn(After(arguments, "--input")))
                    Images[name] = LoadedId ?? loaded;
                return Result(0);
            case "image" when arguments[3] == "save":
                File.WriteAllText(After(arguments, "--output"), "archive");
                return Result(0);
            case "tag":
                Images[arguments[4]] = Images.GetValueOrDefault(arguments[3], arguments[3]);
                return Result(0);
            case "history":
                return Result(0, History);
            case "run":
                if (arguments.Contains("--run-id")) _runId = After(arguments, "--run-id");
                return StartsContainers ? Result(0) : Result(125, "", "no space");
            case "wait":
                return Result(0, "1\n");
            case "create":
                return StartsContainers ? Result(0) : Result(125, "", "no space");
            case "exec":
                if (arguments.Contains("--run-id")) _runId = After(arguments, "--run-id");
                return Exec;
            case "inspect":
                return Result(0, arguments[4].Contains("Created", StringComparison.Ordinal)
                    ? $"{Created:O}\n"
                    : IsRunning ? "true\n" : "false\n");
            case "cp" when arguments[3] == "-":
                using (var archive = new TarReader(input!))
                    while (await archive.GetNextEntryAsync() is { } entry)
                        CopiedIn.Add((
                            arguments[4], entry.Name, await new StreamReader(entry.DataStream ?? Stream.Null).ReadToEndAsync(),
                            entry.ModificationTime));
                return Result(0);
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
            if (!HasMutationReport) return Result(1, "", "Could not find the file");
            await ContainerResultsTests.Archive(ContainerResultsTests.File(
                    $"mutation/A_{_runId}/reports/mutation-report.json",
                    """{ "schemaVersion": "1", "thresholds": {}, "projectRoot": "/app/project", "files": {} }"""))
                .CopyToAsync(output);
            return Result(0);
        }

        // The runs of the image's check have a number, and those of an attempt don't.
        var last = source[source.IndexOf(':') - 1];
        var number = char.IsAsciiDigit(last) ? last - '0' : 1;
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

        if (HasCoverage)
        {
            files.Add(ContainerResultsTests.File($"coverage/collection_{_runId}.json", $$"""{ "runId": "{{_runId}}" }"""));
            files.Add(ContainerResultsTests.File(
                $"coverage/merged_{_runId}.cobertura.xml",
                """
                <coverage line-rate="1"><packages><package name="A"><classes>
                <class name="N.Widget" filename="src/Widget.cs" line-rate="1"><methods /><lines /></class>
                </classes></package></packages></coverage>
                """));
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
