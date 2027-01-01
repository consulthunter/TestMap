using System.Globalization;

namespace TestMap.Rules;

/// <summary>The last baseline of a repository, as a database has it.</summary>
/// <param name="Key">What it was measured with, from <see cref="CollectionRules.Key"/>.</param>
/// <param name="Answers">The answers about its environment, by question.</param>
/// <param name="Problem">Why its results aren't complete, or empty.</param>
/// <param name="AnalysisProblem">Why its code has to be analyzed again, or empty.</param>
public sealed record CollectedResults(
    string RunId,
    string Key,
    IReadOnlyDictionary<string, string> Answers,
    string Problem,
    string AnalysisProblem = "");

/// <summary>Everything besides the answers about the environment that can change what is collected.</summary>
public sealed record CollectionInputs
{
    /// <summary>Docker's id. It stands for the commit, the packages and the .NET versions.</summary>
    public required string Image { get; init; }

    /// <summary>The versions of Stryker and the coverage tools, which are layers on top of the image.</summary>
    public required string Tools { get; init; }

    public required int StrykerConcurrency { get; init; }

    /// <summary>How much of the machine a container gets, from <see cref="MachineRules.Divide"/>.</summary>
    public required string Machine { get; init; }

    public required string Commit { get; init; }

    /// <summary>A checksum of the commands that run in the containers, without their time limits.</summary>
    public required string Plan { get; init; }

    /// <summary>A checksum of what the config says about the repository's own assertions, or <c>none</c>.</summary>
    public required string Assertions { get; init; }

    /// <summary>How many calls the way from a test to a method can have.</summary>
    public required int CallDepth { get; init; }

    /// <summary>The last migration of this build.</summary>
    public required string Layout { get; init; }

    /// <summary>The versions of the packages that read the code.</summary>
    public required string Libraries { get; init; }
}

/// <summary>Whether what an earlier run collected from a repository still stands.</summary>
public static class CollectionRules
{
    public const string CollectionId = "collection";

    /// <summary>The question under which <see cref="Key"/> is stored, beside the answers about the environment.</summary>
    public const string KeyId = "collection-key";

    /// <summary>The question under which it is stored whether all code was analyzed.</summary>
    public const string AnalysisId = "collection-analysis";

    /// <summary>The answer to <see cref="AnalysisId"/> when nothing is missing.</summary>
    public const string Complete = "complete";

    private const string Separator = "; ";
    private const string Image = "image";
    private const string Libraries = "libraries";

    private static readonly Dictionary<string, string> Names = new()
    {
        [Image] = "the image",
        ["tools"] = "Stryker or a coverage tool",
        ["stryker-concurrency"] = "the setting StrykerConcurrency",
        ["machine"] = "how much of the machine a container gets",
        ["rules"] = "the rules",
        ["commit"] = "the commit",
        ["plan"] = "the steps that run",
        ["assertions"] = "the setting ProjectAssertions",
        ["call-depth"] = "the setting MaxTestCodeDepth",
        ["layout"] = "the layout of the database",
        [Libraries] = "the packages that read the code"
    };

    /// <summary>
    /// Everything besides the answers about the environment that can change a collection. Two runs with the same text can use
    /// each other's.
    /// </summary>
    public static string Key(CollectionInputs inputs)
    {
        return MeasuredWith(inputs.Image, inputs.Tools, inputs.StrykerConcurrency, inputs.Machine) + string.Create(
            CultureInfo.InvariantCulture,
            $"; commit={inputs.Commit}; plan={inputs.Plan}; assertions={inputs.Assertions}; call-depth={inputs.CallDepth}; " +
            $"layout={inputs.Layout}; {Libraries}={inputs.Libraries}");
    }

    /// <summary>What has to be the same for every attempt of an experiment.</summary>
    /// <param name="image">Docker's id, or <c>shared</c>.</param>
    public static string MeasuredWith(string image, string tools, int strykerConcurrency, string machine)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{Image}={image}; tools={tools}; stryker-concurrency={strykerConcurrency}; machine={machine}; rules={RuleVersions.All}");
    }

    /// <summary>
    /// The key with another id for the image. Docker can give an image another id on another machine, although its content is
    /// the same.
    /// </summary>
    public static string WithImage(string key, string image)
    {
        return string.Join(Separator, Read(key).Select(x => $"{x.Name}={(x.Name == Image ? image : x.Value)}"));
    }

    /// <summary>Whether no run of this build can use it any more, whatever the config says.</summary>
    /// <param name="key">What the database was collected with.</param>
    /// <param name="layout">The last migration of this build.</param>
    /// <param name="libraries">The packages of this build that read the code.</param>
    public static bool IsFromAnotherBuild(string key, string layout, string libraries)
    {
        var parts = Read(key).ToDictionary(x => x.Name, x => x.Value);
        return parts.GetValueOrDefault("rules") != RuleVersions.All || parts.GetValueOrDefault("layout") != layout ||
               parts.GetValueOrDefault(Libraries) != libraries;
    }

    [Rule(RuleGroup.Environment, 17, CollectionId, "Is what was collected from a repository used again?",
        Steps =
        [
            "**`collect-tests`:** never. It always collects again, into a new database.",
            "**`experiment`, no:** when the repository has no saved image, or runs in the shared one.",
            "**`experiment`, no:** when something is another one now: the commit; the image by its id, which stands for the " +
            "packages and .NET; the versions of Stryker and the coverage tools; an answer about the environment, such as the " +
            "framework, what is tested or what is mutated; the steps that run; [how much of the machine](#machine) a " +
            "container gets; the settings `StrykerConcurrency`, `ProjectAssertions` for this repository, or `MaxTestCodeDepth`; the versions of the rules or of the code analysis; the packages that " +
            "read the code; or the layout of the database.",
            "**`experiment`, no:** when the baseline failed, or lacks test results, usable coverage or one of the reports that " +
            "mutation testing should leave.",
            "**Yes** otherwise. No code is analyzed again, no test runs and no mutant.",
            "**In an output folder that holds an experiment,** its own database is used, and the run stops when something of the " +
            "above is another one now. A new version of the packages that read the code is only a warning there."
        ],
        Notes =
        [
            "The log says what is different or missing.",
            "It can come from `collect-tests` or from any experiment on the same commit, also one with another output folder: " +
            "[saved databases](../SETUP.md#saved-databases).",
            "Some tests may fail in it. That is a result, not a reason to run them again.",
            "The sessions of Stryker and the processors count because a busier machine can make a mutant time out. The time limits don't " +
            "count: a limit takes a result away, and what lacks a result isn't kept.",
            "An update of TestMap that changes none of this collects nothing again.",
            "When Stryker gives no report for a repository, every start tries again.",
            "When a project couldn't be analyzed, or its packages couldn't be downloaded for the analysis, the next start analyzes " +
            "the code again. Until that works, the database isn't kept for other experiments.",
            "An experiment that goes on skips the attempts that are done. It stops when they were measured with another image, " +
            "other tools, another `StrykerConcurrency`, another share of the machine or other rules, because one experiment can't mix the two."
        ],
        Recorded = "`environment_records`: the run that the results come from, in `collection-key` what it was collected " +
                   "with, and in `collection-analysis` whether all code was analyzed. `candidate_baselines.stable_key`: what an " +
                   "experiment was measured with")]
    public static (bool CanReuse, string Reason) Reuse(
        CollectedResults? earlier, IReadOnlyList<EnvironmentAnswer> answers, string key, bool goesOn = false)
    {
        if (earlier == null) return (false, "The database has no complete collection.");
        if (earlier.Problem.Length > 0) return (false, earlier.Problem);

        var then = Read(earlier.Key);
        var now = Read(key);
        var different = now.Concat(then).Select(x => x.Name).Distinct()
            .Select(x => (Name: x, Then: ValueOf(then, x), Now: ValueOf(now, x)))
            .Where(x => x.Then != x.Now && !(goesOn && x.Name == Libraries))
            .Select(x => Describe(Names.GetValueOrDefault(x.Name, x.Name), x.Then, x.Now))
            .Concat(answers
                .Where(x => !earlier.Answers.TryGetValue(x.Question, out var value) || value != x.Value)
                .Select(x => Describe($"the answer about {x.Question}", earlier.Answers.GetValueOrDefault(x.Question), x.Value)))
            .ToList();
        return different.Count > 0
            ? (false, $"Not the same as when it was collected: {string.Join("; ", different)}.")
            : (true, $"Same commit, image, tools, settings and rules as in the run {earlier.RunId}.");
    }

    private static List<(string Name, string Value)> Read(string key)
    {
        return key.Split(Separator).Select(x => x.Split('=', 2))
            .Select(x => (x[0], x.Length > 1 ? x[1] : string.Empty)).ToList();
    }

    private static string? ValueOf(List<(string Name, string Value)> parts, string name)
    {
        return parts.Where(x => x.Name == name).Select(x => x.Value).FirstOrDefault();
    }

    /// <summary>Of several versions in one text, only the ones that differ.</summary>
    private static string Describe(string what, string? then, string? now)
    {
        var separator = (then ?? now ?? string.Empty).Contains(", ") ? ", " : " ";
        var before = (then ?? "nothing").Split(separator);
        var after = (now ?? "nothing").Split(separator);
        return $"{what} ({Only(before, after)} then, {Only(after, before)} now)";

        string Only(string[] of, string[] other)
        {
            var left = of.Except(other).ToList();
            return left.Count == 0 ? "less" : string.Join(separator, left);
        }
    }
}
