using System.Formats.Tar;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TestMap.Services.TestExecution;
using TestMap.Services.TestExecution.Images;
using TestMap.Services.TestExecution.Plan;

namespace TestMap.UnitTests.TestExecution.Images;

/// <summary>
/// A stand-in for Docker that remembers every command. It reads the plan that a container gets, and leaves the files that
/// the plan asks for, as <c>run.py</c> and the tools would.
/// </summary>
internal sealed partial class FakeDocker : IDockerCli
{
    public const string SharedImage = "testmap4/validation-sdk-all:latest";

    /// <summary>A label of the shared image, with these two versions of Stryker and of a coverage tool.</summary>
    public static string ToolsWith(int stryker, int coverage)
    {
        return $"dotnet-stryker {stryker}, dotnet-coverage {coverage}, dotnet-reportgenerator-globaltool 1";
    }

    private readonly Dictionary<string, FakeContainer> _containers = [];
    private int _built;

    /// <summary>The images of repositories on this machine: the id of each name.</summary>
    public Dictionary<string, string> Images { get; } = [];

    /// <summary>When an image got its name. Any other one got it long ago.</summary>
    public Dictionary<string, DateTimeOffset> NamedAt { get; } = [];

    /// <summary>The labels of the images that were built here, by their id.</summary>
    private Dictionary<string, Dictionary<string, string>> Labels { get; } = [];

    /// <summary>The tools label of the shared image. Empty when it has none.</summary>
    public string Tools { get; set; } = ToolsWith(1, 1);

    /// <summary>What <c>docker history</c> says, with the newest layer first.</summary>
    public string History { get; set; } = "5\tCOPY tools\n20\tRUN build\n0\tENV DOTNET_ROOT=/usr/share/dotnet\n900\tCOPY /dotnet\n";

    /// <summary>What the id of a loaded image is, when this Docker doesn't use the one in the archive.</summary>
    public string? LoadedId { get; set; }

    public List<IReadOnlyList<string>> Calls { get; } = [];

    /// <summary>The stages of a repository's own image that were built.</summary>
    public List<string> Stages { get; } = [];

    /// <summary>The Dockerfiles of the layers with tools that were built.</summary>
    public List<string> Layers { get; } = [];

    /// <summary>A stage, or the name of a layer.</summary>
    public string? FailingStage { get; set; }
    public bool HasTools { get; set; } = true;
    public bool StartsContainers { get; set; } = true;

    /// <summary>What Docker says when it won't remove an image.</summary>
    public string? Refuses { get; set; }

    /// <summary>Its processors and its memory in bytes.</summary>
    public string Machine { get; set; } = "12 32500000000\n";

    public string Leftovers { get; set; } = string.Empty;

    /// <summary>
    /// The tests that each run finds, named by their method and arguments. One with an exclamation mark fails. Null
    /// leaves no results.
    /// </summary>
    public string[]?[] Runs { get; set; } = [["a"], ["a"], ["a"]];

    /// <summary>Whether the first coverage tool leaves results and no coverage, so that the tests run again with the other.</summary>
    public bool RunsTestsTwice { get; set; }

    /// <summary>Whether a run leaves coverage, of the file <c>src/Widget.cs</c>. Without it, the other tool finds no test.</summary>
    public bool HasCoverage { get; set; } = true;

    /// <summary>The commands that end well and leave nothing, by their name in the plan.</summary>
    public HashSet<string> RunsNothing { get; } = [];

    /// <summary>The commands that the time limit ends, by their name in the plan.</summary>
    public HashSet<string> TimedOut { get; } = [];

    /// <summary>Whether Stryker leaves a report.</summary>
    public bool HasMutationReport { get; set; } = true;

    /// <summary>When every container was made.</summary>
    public static readonly DateTimeOffset Created = new(2031, 2, 3, 4, 5, 6, 789, TimeSpan.Zero);

    /// <summary>What went into each container: the path, the content and the time of the file.</summary>
    public List<(string Container, string Path, string Content, DateTimeOffset Time)> CopiedIn { get; } = [];

    /// <summary>What every command of a plan gives back.</summary>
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
            case "info":
                return Result(0, Machine);
            case "build":
                return Build(arguments);
            case "image" when arguments[3] == "inspect" && arguments[^1] == SharedImage:
                if (!HasTools) return Result(1);
                return Result(0, LabelIn(arguments[5]) != null ? $"{Tools}\n" : "sha256:tools\n");
            case "image" when arguments[3] == "inspect":
                if (!Images.TryGetValue(arguments[^1], out var id)) return Result(1);
                if (LabelIn(arguments[5]) is { } label)
                    return Result(0, (Labels.GetValueOrDefault(id)?.GetValueOrDefault(label) ?? "<no value>") + "\n");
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
                return StartsContainers ? RunWithMounts(arguments) : Result(125, "", "no space");
            case "wait":
                return Result(0, "1\n");
            case "logs":
                return Exec;
            case "create":
                if (!StartsContainers) return Result(125, "", "no space");
                _containers[After(arguments, "--name")] = new FakeContainer();
                return Result(0);
            case "exec" when arguments[4] == "python3":
                return RunStep(arguments);
            case "exec":
                return Exec;
            case "inspect":
                return Result(0, arguments[4].Contains("Created", StringComparison.Ordinal)
                    ? $"{Created:O}\n"
                    : IsRunning ? "true\n" : "false\n");
            case "cp" when arguments[3] == "-":
                await CopyInAsync(arguments[4], input!);
                return Result(0);
            case "cp":
                return await CopyOutAsync(arguments[3], output!);
            default:
                return Result(0);
        }
    }

    private ProcessExecutionResult Build(IReadOnlyList<string> arguments)
    {
        var isLayer = !arguments.Contains("--target");
        var name = arguments.Contains("--tag") ? After(arguments, "--tag") : null;
        if (isLayer) Layers.Add(File.ReadAllText(Path.Combine(arguments[^1], "Dockerfile")));
        else
        {
            Assert.True(File.Exists(Path.Combine(arguments[^1], "source.tar")));
            Stages.Add(After(arguments, "--target"));
        }

        if (FailingStage != null && (isLayer ? name!.EndsWith("-" + FailingStage) : Stages[^1] == FailingStage))
            return Result(1, "", "#9 building\n#9 0.800   error NU1: x\n");
        if (name == null) return Result(0);

        // The layers have their own numbers, so that a test can tell the first image from the second.
        var id = isLayer ? $"sha256:layer{Layers.Count}" : $"sha256:id{++_built}";
        Images[name] = id;
        Labels[id] = arguments.Where((_, i) => i > 0 && arguments[i - 1] == "--label")
            .Select(x => x.Split('=', 2)).ToDictionary(x => x[0], x => x[1]);
        return Result(0);
    }

    private static string? LabelIn(string format)
    {
        var match = Label().Match(format);
        return match.Success ? match.Groups[1].Value : null;
    }

    [GeneratedRegex(@"\.Labels ""([^""]+)""")]
    private static partial Regex Label();

    /// <summary>A step in a waiting container.</summary>
    private ProcessExecutionResult RunStep(IReadOnlyList<string> arguments)
    {
        Assert.Equal("/app/testmap/run.py", arguments[5]);
        var container = _containers[arguments[3]];
        if (!IsRunning) return Exec;
        // The runs of the image's check have a number, and those of an attempt don't.
        var last = arguments[3][^1];
        var exitCode = Run(container, char.IsAsciiDigit(last) ? last - '0' : 1, arguments[6], arguments.Skip(7).ToList());
        return Exec with { ExitCode = exitCode };
    }

    /// <summary>A step in the shared image, which has the checkout and the plan as folders of this machine.</summary>
    private ProcessExecutionResult RunWithMounts(IReadOnlyList<string> arguments)
    {
        var mounts = arguments.Where((_, i) => i > 0 && arguments[i - 1] == "-v")
            .Select(x => x.Split(":/app/")).ToDictionary(x => x[1], x => x[0]);
        var container = new FakeContainer
        {
            Plan = JsonNode.Parse(File.ReadAllText(Path.Combine(mounts["testmap"], RunPlan.FileName)))
        };
        Assert.True(File.Exists(Path.Combine(mounts["testmap"], RunnerFiles.Script)));
        var step = arguments.Skip(arguments.ToList().IndexOf("/app/testmap/run.py") + 1).ToList();
        Run(container, 1, step[0], step.Skip(1).ToList());
        foreach (var (path, content) in container.Files)
        {
            var file = Path.Combine(mounts["project"], path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, content);
        }

        foreach (var (name, record) in container.Records) File.WriteAllText(Path.Combine(mounts["testmap"], name), record);
        return Result(0);
    }

    private int Run(FakeContainer container, int number, string step, IReadOnlyList<string> only)
    {
        var commands = container.Plan!["steps"]![step]!.AsArray()
            .Where(x => only.Count == 0 || only.Contains((string)x!["name"]!)).ToList();
        var records = new JsonArray();
        foreach (var command in commands)
        {
            var name = (string)command!["name"]!;
            var patterns = command["results"]!.AsArray().Select(x => (string)x!).ToList();
            var timedOut = TimedOut.Contains(name);
            var written = timedOut || RunsNothing.Contains(name) ? [] : Leave(step, number, name[(name.LastIndexOf('-') + 1)..], patterns);
            foreach (var (path, content) in written) container.Files[path] = content;
            var inputs = command["command"]!.AsArray().Any(x => x is JsonObject)
                ? container.Files.Keys.Where(x => x.EndsWith(".cobertura.xml") && !written.ContainsKey(x)).ToArray()
                : [];
            records.Add(new JsonObject
            {
                ["name"] = name,
                ["command"] = new JsonArray(command["command"]!.AsArray()
                    .Where(x => x is JsonValue).Select(x => x!.DeepClone()).ToArray()),
                ["inputs"] = new JsonArray(inputs.Select(x => (JsonNode)x).ToArray()),
                ["started"] = "2031-02-03T04:05:06Z",
                ["seconds"] = 1.5,
                ["exit_code"] = timedOut ? 124 : IsFailure(step, number) ? 1 : Exec.ExitCode,
                ["timed_out"] = timedOut,
                ["log"] = $"{name}.log",
                ["results"] = new JsonArray(written.Keys.Order(StringComparer.Ordinal).Select(x => (JsonNode)x).ToArray())
            });
        }

        var exitCode = records.Select(x => (int)x!["exit_code"]!).FirstOrDefault(x => x != 0);
        container.Records[StepRecord.FileName(step)] =
            new JsonObject { ["step"] = step, ["exit_code"] = exitCode, ["commands"] = records }.ToJsonString();
        return exitCode;
    }

    private bool IsFailure(string step, int number)
    {
        return step == PlanSteps.TestsOther && !RunsTestsTwice || step is PlanSteps.Tests && Runs[number - 1] == null;
    }

    /// <param name="command">The number of the command in its step.</param>
    private Dictionary<string, string> Leave(string step, int number, string command, IReadOnlyList<string> patterns)
    {
        const string coverage =
            """
            <coverage line-rate="1"><packages><package name="A"><classes>
            <class name="N.Widget" filename="src/Widget.cs" line-rate="1"><methods /><lines /></class>
            </classes></package></packages></coverage>
            """;
        // A second command of the same step has a file of its own, and the first has the short name.
        var file = command == "1" ? $"{number}" : $"{number}-{command}";
        switch (step)
        {
            case PlanSteps.Tests or PlanSteps.TestsOther when Runs[number - 1] is { } tests && !IsFailure(step, number):
                var isFirstOfTwo = RunsTestsTwice && step == PlanSteps.Tests;
                var trx = ContainerResultsTests.Trx(tests
                    .Select((x, i) => (
                        $"{i}", "a.dll", x.TrimEnd('!'), x.EndsWith('!') ? "Failed" : "Passed", x.TrimEnd('!').Split('(')[0]))
                    .ToArray());
                var left = new Dictionary<string, string>
                {
                    [isFirstOfTwo ? $"coverage/first{file}.trx" : $"coverage/run{file}.trx"] = trx
                };
                if (HasCoverage && !isFirstOfTwo) left[$"coverage/{file}/a.cobertura.xml"] = coverage;
                return left;
            case PlanSteps.Merge:
                return patterns.ToDictionary(x => x, _ => coverage);
            case PlanSteps.Mutation when HasMutationReport:
                return patterns.ToDictionary(
                    x => x, _ => """{ "schemaVersion": "1", "thresholds": {}, "projectRoot": "/app/project", "files": {} }""");
            default:
                return [];
        }
    }

    private async Task CopyInAsync(string target, Stream input)
    {
        var (name, folder) = (target.Split(':')[0], target.Split(':')[1]);
        using var archive = new TarReader(input);
        while (await archive.GetNextEntryAsync() is { } entry)
        {
            if (entry.EntryType == TarEntryType.Directory) continue;
            var content = await new StreamReader(entry.DataStream ?? Stream.Null).ReadToEndAsync();
            if (folder == "/app/project")
            {
                CopiedIn.Add((target, entry.Name, content, entry.ModificationTime));
                _containers[name].Files[entry.Name] = content;
            }
            else if (entry.Name == $"testmap/{RunPlan.FileName}") _containers[name].Plan = JsonNode.Parse(content);
            else Assert.Equal((RunnerFiles.ReadScript(), $"testmap/{RunnerFiles.Script}"), (content, entry.Name));
        }
    }

    private async Task<ProcessExecutionResult> CopyOutAsync(string source, Stream output)
    {
        var container = _containers[source.Split(':')[0]];
        var path = source.Split(':')[1];
        var files = path.StartsWith("/app/testmap/", StringComparison.Ordinal)
            ? container.Records.Where(x => path == "/app/testmap/" + x.Key).ToList()
            : container.Files.Where(x => ("/app/project/" + x.Key).StartsWith(path + "/", StringComparison.Ordinal)).ToList();
        if (files.Count == 0) return Result(1, "", "Could not find the file");
        await ContainerResultsTests.Archive(files.Select(x => ContainerResultsTests.File(x.Key, x.Value)).ToArray())
            .CopyToAsync(output);
        return Result(0);
    }

    private sealed class FakeContainer
    {
        public JsonNode? Plan { get; set; }
        public Dictionary<string, string> Files { get; } = [];
        public Dictionary<string, string> Records { get; } = [];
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
