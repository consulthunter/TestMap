using System.Text.RegularExpressions;
using TestMap.Models.Code;
using TestMap.Rules;
using YamlDotNet.RepresentationModel;

namespace TestMap.Services.ProjectDiscovery.Ci;

/// <summary>
/// Reads the GitHub Actions workflows of a repository and finds the jobs that run <c>dotnet test</c>. The files are
/// other people's, so they are only read: nothing in them is run, fetched or passed to a shell. It follows the
/// repository's own reusable workflows and composite actions, and nothing outside the repository.
/// </summary>
internal sealed partial class CiWorkflowReader
{
    private const string WorkflowFolder = ".github/workflows";
    private const int MostFiles = 200;
    private const int MostJobs = 2000;

    /// <summary>How far a workflow or action may lead to another. GitHub's own limit is about the same.</summary>
    private const int DeepestCall = 8;

    private static readonly string[] OtherSystems =
    [
        "azure-pipelines.yml", "azure-pipelines.yaml", "appveyor.yml", ".appveyor.yml", ".travis.yml", ".gitlab-ci.yml",
        "Jenkinsfile", ".circleci/config.yml", "bitbucket-pipelines.yml"
    ];

    private readonly string _repository;
    private readonly Dictionary<string, YamlMappingNode?> _files = [];
    private readonly List<CiTestJob> _jobs = [];
    private readonly List<string> _notes = [];
    private int _jobsRead;

    private CiWorkflowReader(string repository)
    {
        _repository = repository;
    }

    public static CiReading Read(string repository)
    {
        var reader = new CiWorkflowReader(repository);
        reader.ReadWorkflows();
        if (reader._jobs.Count == 0 && reader._files.Count > 0)
            reader._notes.Insert(0, "No workflow runs `dotnet test` itself.");
        return new CiReading(reader._jobs, reader._notes.Distinct().ToList());
    }

    private void ReadWorkflows()
    {
        var folder = Path.Combine(_repository, WorkflowFolder);
        var files = Directory.Exists(folder) && !CiPaths.GoesThroughLink(_repository, WorkflowFolder)
            ? Directory.GetFiles(folder)
                .Select(x => $"{WorkflowFolder}/{Path.GetFileName(x)}")
                .Where(x => x.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) ||
                            x.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.Ordinal)
                .Take(MostFiles)
                .ToList()
            : [];
        if (files.Count == 0) _notes.Add("The repository has no GitHub Actions workflow.");

        foreach (var file in files)
        {
            if (Load(file) is not { } workflow)
            {
                _notes.Add($"{file} can't be read.");
                continue;
            }

            var events = EventsOf(workflow);
            // A workflow that is only called runs with the inputs of its caller, and is read from there.
            if (events.Count == 1 && events[0] == "workflow_call") continue;
            var runsOnChanges = events.Any(x => x is "push" or "pull_request" or "pull_request_target" or "merge_group");
            ReadWorkflow(file, workflow, new CiScope(), string.Empty, runsOnChanges, false, 0);
        }

        foreach (var system in OtherSystems.Where(x => File.Exists(Path.Combine(_repository, x))))
            _notes.Add($"{system} belongs to another CI system, which TestMap doesn't read.");
    }

    private void ReadWorkflow(
        string file,
        YamlMappingNode workflow,
        CiScope scope,
        string calledFrom,
        bool runsOnChanges,
        bool hasOpenCondition,
        int depth)
    {
        scope = scope.With(env: Merge(new Dictionary<string, string>(), workflow.Get("env"), scope));
        foreach (var (id, job) in workflow.Get("jobs").Entries())
        {
            var condition = scope.Holds(job.Get("if").Text());
            if (condition == false) continue;
            var open = hasOpenCondition || condition == null;

            if (job.Get("uses") is YamlScalarNode uses)
            {
                CallWorkflow(file, job, uses, scope, calledFrom, runsOnChanges, open, depth);
                continue;
            }

            var defaults = job.Get("defaults").Get("run") ?? workflow.Get("defaults").Get("run");
            foreach (var combination in CiMatrix.Expand(job.Get("strategy").Get("matrix"), scope))
            {
                if (++_jobsRead > MostJobs) return;
                ReadJob(file, id, job, defaults, scope.With(matrix: combination), calledFrom, runsOnChanges, open);
            }
        }
    }

    private void CallWorkflow(
        string file,
        YamlNode job,
        YamlScalarNode uses,
        CiScope scope,
        string calledFrom,
        bool runsOnChanges,
        bool hasOpenCondition,
        int depth)
    {
        var place = new CiPlace(file, uses.Line());
        if (!uses.Text().StartsWith("./", StringComparison.Ordinal))
        {
            _notes.Add($"{place}, uses `{Shown(uses.Text())}`, a workflow of another repository, which TestMap doesn't read.");
            return;
        }

        if (depth >= DeepestCall || CiPaths.Resolve(string.Empty, uses.Text()) is not { } path || Load(path) is not { } workflow)
        {
            _notes.Add($"{place}, uses `{Shown(uses.Text())}`, which can't be read.");
            return;
        }

        var inputs = Inputs(workflow.Get("on").Get("workflow_call").Get("inputs"), job.Get("with"), scope);
        ReadWorkflow(
            path,
            workflow,
            new CiScope { Inputs = inputs },
            calledFrom.Length > 0 ? calledFrom : file,
            runsOnChanges,
            hasOpenCondition,
            depth + 1);
    }

    private void ReadJob(
        string file,
        string id,
        YamlNode job,
        YamlNode? defaults,
        CiScope scope,
        string calledFrom,
        bool runsOnChanges,
        bool hasOpenCondition)
    {
        var runsOn = job.Get("runs-on");
        var system = job.Get("container") != null ? "linux" : SystemOf(runsOn, scope);
        scope = scope.With(system: system);
        scope = scope.With(env: Merge(scope.Env, job.Get("env"), scope));

        var state = new JobState { HasOpenCondition = hasOpenCondition };
        if (job.Get("container") != null) state.SdkProblem = "the job runs in a container with an SDK of its own";
        ReadSteps(file, job.Get("steps"), defaults, scope, state, 0);
        if (state.Commands.Count == 0) return;

        var sdks = state.Sdks.Select(x => x.Version).Distinct().ToList();
        var values = string.Join(", ", scope.Matrix.Values.Where(x => x.IsKnown()));
        _jobs.Add(new CiTestJob
        {
            Name = Shown(values.Length > 0 ? $"{id} ({values})" : id),
            CalledFrom = calledFrom,
            System = system,
            SystemPlace = new CiPlace(file, (runsOn ?? job).Line()),
            Sdks = state.SdkProblem.Length == 0 ? sdks : [],
            SdkPlace = state.Sdks.FirstOrDefault(x => x.Version == CiRules.NewestSdk(sdks)).Place,
            SdkProblem = state.SdkProblem,
            RunsOnChanges = runsOnChanges,
            HasOpenCondition = state.HasOpenCondition,
            Commands = state.Commands
        });
    }

    private void ReadSteps(string file, YamlNode? steps, YamlNode? defaults, CiScope scope, JobState state, int depth)
    {
        foreach (var step in steps.Items())
        {
            var condition = scope.With(env: Known(scope.Env, state)).Holds(step.Get("if").Text());
            if (condition == false) continue;
            var own = scope.With(env: Merge(Known(scope.Env, state), step.Get("env"), scope));

            if (step.Get("uses") is YamlScalarNode uses)
                ReadAction(file, step, uses, own, state, condition == null, depth);
            else if (step.Get("run") is YamlScalarNode run)
                ReadScript(file, step, run, defaults, own, state, condition == null);
        }
    }

    private void ReadAction(
        string file,
        YamlNode step,
        YamlScalarNode uses,
        CiScope scope,
        JobState state,
        bool isOpen,
        int depth)
    {
        var name = uses.Text();
        var place = new CiPlace(file, uses.Line());
        if (name.StartsWith("actions/setup-dotnet@", StringComparison.OrdinalIgnoreCase))
        {
            ReadSetup(file, step, scope, state, isOpen);
            return;
        }

        if (!name.StartsWith("./", StringComparison.Ordinal))
        {
            if (name.Contains("setup-dotnet", StringComparison.OrdinalIgnoreCase) && state.SdkProblem.Length == 0)
                state.SdkProblem = $"`{Shown(name)}` of another repository sets it up";
            return;
        }

        var action = CiPaths.Resolve(string.Empty, name) is { } folder && depth < DeepestCall
            ? new[] { "action.yml", "action.yaml" }
                .Select(x => folder.Length == 0 ? x : $"{folder}/{x}")
                .Select(x => (Path: x, Node: Load(x)))
                .FirstOrDefault(x => x.Node != null)
            : default;
        if (action.Node == null)
        {
            _notes.Add($"{place}, uses `{Shown(name)}`, which can't be read.");
            return;
        }

        var runs = action.Node.Get("runs");
        if (runs.Get("using").Text() != "composite") return;

        var wasOpen = state.HasOpenCondition;
        var commandsBefore = state.Commands.Count;
        var wasOpenSetup = state.OpenSetup;
        state.OpenSetup |= isOpen;
        ReadSteps(
            action.Path,
            runs.Get("steps"),
            null,
            scope.With(inputs: Inputs(action.Node.Get("inputs"), step.Get("with"), scope)),
            state,
            depth + 1);
        state.OpenSetup = wasOpenSetup;
        state.HasOpenCondition = wasOpen || state.HasOpenCondition || (isOpen && state.Commands.Count > commandsBefore);
    }

    private void ReadSetup(string file, YamlNode step, CiScope scope, JobState state, bool isOpen)
    {
        // What is set up after the tests doesn't matter to them.
        if (state.Commands.Count > 0) return;

        var with = step.Get("with");
        var versions = with.Get("dotnet-version");
        var globalJson = with.Get("global-json-file");
        var found = new List<(string Version, CiPlace Place)>();
        if (versions is YamlScalarNode list)
            found.AddRange(scope.Resolve(list.Text())
                .Split('\n', StringSplitOptions.TrimEntries)
                .Select((version, i) => (version, new CiPlace(file, list.LineOf(i))))
                .Where(x => x.version.Length > 0));
        if (globalJson != null)
            found.Add((CiPaths.Resolve(string.Empty, scope.Resolve(globalJson.Text())) is { } path &&
                      !CiPaths.GoesThroughLink(_repository, path)
                ? GlobalJsonSdk.Read(Path.Combine(_repository, path)).Version
                : CiText.Unknown.ToString(), new CiPlace(file, globalJson.Line())));
        if (found.Count == 0) return; // It then takes the global.json at the top, as TestMap does.

        if (isOpen || state.OpenSetup)
            state.SdkProblem = "it is set up only under a condition";
        else if (found.All(x => SdkVersion().IsMatch(x.Version)))
            state.Sdks.AddRange(found);
        else
            state.SdkProblem = "its version comes from a value that TestMap can't read";
    }

    private void ReadScript(
        string file,
        YamlNode step,
        YamlScalarNode run,
        YamlNode? defaults,
        CiScope scope,
        JobState state,
        bool isOpen)
    {
        var text = scope.Resolve(run.Text());
        var shellName = scope.Resolve((step.Get("shell") ?? defaults.Get("shell")).Text());
        var folder = CiPaths.Resolve(
            string.Empty,
            scope.Resolve((step.Get("working-directory") ?? defaults.Get("working-directory")).Text()));

        if (ShellOf(shellName, scope.System) is not { } shell)
        {
            if (MentionsTest().IsMatch(text))
                state.Commands.Add(Unusable(new CiPlace(file, run.Line()), "TestMap doesn't know its shell"));
            return;
        }

        var variables = new Dictionary<string, string>(
            scope.Env,
            shell == CiShell.Bash ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase)
        {
            ["GITHUB_WORKSPACE"] = CiPaths.Workspace
        };
        var commandsBefore = state.Commands.Count;
        foreach (var command in new CiScript(text, shell, variables).Commands())
        {
            // Text with expressions over several lines would shift the lines, so those keep the start of the step.
            var line = text.Count(x => x == '\n') == run.Text().Count(x => x == '\n') ? run.LineOf(command.Line) : run.Line();
            var place = new CiPlace(file, line);
            var words = command.Words.SkipWhile(x => Assignment().IsMatch(x)).ToList();
            if (words.Count == 0 || words[0] == "export")
            {
                foreach (var match in command.Words.Select(x => Assignment().Match(x)).Where(x => x.Success))
                    variables[match.Groups[1].Value] = command.InBlock ? CiText.Unknown.ToString() : match.Groups[2].Value;
                continue;
            }

            if (words[0] is "cd" or "chdir" or "pushd" or "popd" or "Set-Location" or "sl" or "Push-Location" or "Pop-Location")
            {
                folder = folder != null && words.Count == 2 && !command.InBlock ? CiPaths.Resolve(folder, words[1]) : null;
                continue;
            }

            if (TestArguments(words) is { } arguments)
                state.Commands.Add(ReadTest(place, folder, arguments, command.InBlock, !IsTest(words, 0)));
            else if (words[0].ToLowerInvariant() is not ("echo" or "printf" or "write-host" or "write-output") &&
                     MentionsTest().IsMatch(string.Join(' ', words)))
                state.Commands.Add(Unusable(place, "`dotnet test` stands inside another command"));
            else if (Script().IsMatch(words[0]) || (words.Count > 1 && Interpreter().IsMatch(words[0]) && words.Any(x => Script().IsMatch(x))))
                _notes.Add($"{place}, runs the script `{Shown(words.First(x => Script().IsMatch(x)))}`, which TestMap doesn't read.");
        }

        if (isOpen && state.Commands.Count > commandsBefore) state.HasOpenCondition = true;

        if (text.Contains("GITHUB_ENV", StringComparison.Ordinal))
            foreach (Match match in EnvironmentName().Matches(text))
                state.Changed.Add(match.Groups[1].Value);
    }

    /// <param name="isCollected">Whether <c>dotnet-coverage collect</c> starts it, which is Microsoft's tool too.</param>
    private CiTestCommand ReadTest(
        CiPlace place, string? folder, IReadOnlyList<string> arguments, bool inBlock, bool isCollected)
    {
        if (inBlock) return Unusable(place, "it stands in a loop or a condition of the script");
        if (folder == null) return Unusable(place, "TestMap can't read the folder that it starts in");

        var test = CiDotnetTest.Read(arguments);
        if (test.Problem.Length > 0) return Unusable(place, test.Problem);

        var (projects, target, problem) = CiPaths.ProjectsOf(_repository, folder, test.Target);
        return problem.Length > 0
            ? Unusable(place, problem)
            : new CiTestCommand
            {
                Place = place,
                Target = target,
                Projects = projects,
                Collector = isCollected ? CoverageCollectorType.MicrosoftCodeCoverage : test.Collector,
                Framework = test.Framework,
                Configuration = test.Configuration,
                Filter = test.Filter,
                LeftOut = test.LeftOut
            };
    }

    /// <summary>What follows <c>dotnet test</c>, also when <c>dotnet-coverage collect</c> starts it. Null otherwise.</summary>
    private static List<string>? TestArguments(List<string> words)
    {
        if (IsTest(words, 0)) return words.Skip(2).ToList();

        var tool = words.IndexOf("dotnet-coverage");
        if (tool < 0 || tool > 3 || words.ElementAtOrDefault(tool + 1) != "collect") return null;
        for (var i = tool + 2; i < words.Count; i++)
        {
            if (IsTest(words, i)) return words.Skip(i + 2).ToList();
            if (!MentionsTest().IsMatch(words[i])) continue;
            // The whole command stands in quotes, as one word.
            var inner = new CiScript(words[i], CiShell.Bash, new Dictionary<string, string>()).Commands().ToList();
            return inner.Count > 0 && IsTest(inner[0].Words, 0) ? inner[0].Words.Skip(2).ToList() : null;
        }

        return null;
    }

    private static bool IsTest(IReadOnlyList<string> words, int at)
    {
        return at + 1 < words.Count && words[at] is "dotnet" or "dotnet.exe" && words[at + 1] == "test";
    }

    private static CiTestCommand Unusable(CiPlace place, string problem)
    {
        return new CiTestCommand { Place = place, Problem = problem };
    }

    private static CiShell? ShellOf(string name, string system)
    {
        return name.Split(' ')[0].ToLowerInvariant() switch
        {
            "" => system == "windows" ? CiShell.PowerShell : system.Length > 0 ? CiShell.Bash : null,
            "bash" or "sh" => CiShell.Bash,
            "pwsh" or "powershell" => CiShell.PowerShell,
            "cmd" => CiShell.Cmd,
            _ => null
        };
    }

    private static string SystemOf(YamlNode? runsOn, CiScope scope)
    {
        var labels = runsOn switch
        {
            YamlScalarNode => [runsOn.Text()],
            YamlSequenceNode => runsOn.Items().Select(x => x.Text()).ToList(),
            YamlMappingNode when runsOn.Get("labels") is YamlSequenceNode list => list.Items().Select(x => x.Text()).ToList(),
            _ => new List<string> { runsOn.Get("labels").Text() }
        };
        var text = scope.Resolve(string.Join(' ', labels)).ToLowerInvariant();
        if (!text.IsKnown()) return string.Empty;

        var systems = new[] { ("ubuntu", "linux"), ("linux", "linux"), ("windows", "windows"), ("macos", "macos") }
            .Where(x => text.Contains(x.Item1))
            .Select(x => x.Item2)
            .Distinct()
            .ToList();
        return systems.Count == 1 ? systems[0] : string.Empty;
    }

    private static List<string> EventsOf(YamlNode workflow)
    {
        return workflow.Get("on") switch
        {
            YamlScalarNode one => [one.Text()],
            YamlSequenceNode list => list.Items().Select(x => x.Text()).ToList(),
            var events => events.Entries().Select(x => x.Key).ToList()
        };
    }

    /// <summary>What a workflow or action is called with, and the defaults for the rest.</summary>
    private static Dictionary<string, string> Inputs(YamlNode? declared, YamlNode? given, CiScope scope)
    {
        var inputs = declared.Entries()
            .Where(x => x.Value.Get("default") is YamlScalarNode)
            .ToDictionary(x => x.Key, x => new CiScope().Resolve(x.Value.Get("default").Text()));
        foreach (var (name, value) in given.Entries()) inputs[name] = scope.Resolve(value.Text());
        return inputs;
    }

    private static Dictionary<string, string> Merge(IReadOnlyDictionary<string, string> outer, YamlNode? env, CiScope scope)
    {
        var merged = new Dictionary<string, string>(outer);
        foreach (var (name, value) in env.Entries())
            merged[name] = value is YamlScalarNode ? scope.Resolve(value.Text()) : CiText.Unknown.ToString();
        return merged;
    }

    /// <summary>The environment without what an earlier step may have changed through GITHUB_ENV.</summary>
    private static Dictionary<string, string> Known(IReadOnlyDictionary<string, string> env, JobState state)
    {
        return env.ToDictionary(x => x.Key, x => state.Changed.Contains(x.Key) ? CiText.Unknown.ToString() : x.Value);
    }

    private YamlMappingNode? Load(string path)
    {
        if (!_files.TryGetValue(path, out var node))
            _files[path] = node = CiPaths.ReadFile(_repository, path) is { } text ? CiYaml.Load(text) : null;
        return node;
    }

    /// <summary>A short, harmless form of a text from a workflow, for a reason or a name.</summary>
    private static string Shown(string text)
    {
        var plain = new string(text.Select(c => c == CiText.Unknown ? '…' : char.IsControl(c) || c == '`' ? ' ' : c).ToArray());
        return plain.Length > 100 ? plain[..100] + "…" : plain;
    }

    private sealed class JobState
    {
        public List<(string Version, CiPlace Place)> Sdks { get; } = [];
        public string SdkProblem { get; set; } = string.Empty;
        public bool OpenSetup { get; set; }
        public bool HasOpenCondition { get; set; }
        public List<CiTestCommand> Commands { get; } = [];

        /// <summary>The variables that a step writes to GITHUB_ENV.</summary>
        public HashSet<string> Changed { get; } = [];
    }

    [GeneratedRegex(@"\bdotnet(\.exe)?\s+test\b")]
    private static partial Regex MentionsTest();

    [GeneratedRegex(@"^([A-Za-z_][A-Za-z0-9_]*)=(.*)$", RegexOptions.Singleline)]
    private static partial Regex Assignment();

    [GeneratedRegex(@"([A-Za-z_][A-Za-z0-9_]*)=")]
    private static partial Regex EnvironmentName();

    [GeneratedRegex(@"\.(ps1|sh|cmd|bat|cake|fsx|csx|py)$", RegexOptions.IgnoreCase)]
    private static partial Regex Script();

    [GeneratedRegex(@"^(bash|sh|pwsh|powershell|cmd|python3?|dotnet)$", RegexOptions.IgnoreCase)]
    private static partial Regex Interpreter();

    [GeneratedRegex(@"^\d{1,2}(\.(\d{1,3}|x))?(\.(\d{1,4}|x|\dxx))?(-[A-Za-z0-9.]+)?$")]
    private static partial Regex SdkVersion();
}
