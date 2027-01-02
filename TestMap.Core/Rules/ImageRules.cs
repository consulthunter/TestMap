using System.Text.RegularExpressions;
using TestMap.Services.ProjectDiscovery;

namespace TestMap.Rules;

/// <summary>The .NET versions in a repository's own image.</summary>
/// <param name="Sdks">The SDKs, the one that the repository asks for first.</param>
/// <param name="RuntimesOf">SDKs of which only the runtime stays, for tests of an older .NET.</param>
/// <param name="Reason">Why these.</param>
public sealed record ImageDotNet(
    IReadOnlyList<string> Sdks,
    IReadOnlyList<string> RuntimesOf,
    string Reason);

/// <summary>One test of a check run.</summary>
/// <param name="Name">Its assembly, class and shown name, with the arguments.</param>
/// <param name="Method">Its assembly, class and method. The whole name again when the method isn't known.</param>
public sealed record FoundTest(string Name, string Method, bool IsMethodKnown, string Outcome);

/// <summary>A test method that didn't have the same cases in every run.</summary>
/// <param name="Cases">How many each run found.</param>
public sealed record ChangedMethod(string Method, IReadOnlyList<int> Cases);

/// <summary>A test that passed in one check run and failed in another.</summary>
/// <param name="Test">Its assembly, class and shown name, or its method when <paramref name="ByMethod"/>.</param>
/// <param name="ByMethod">
/// Whether it stands for all cases of the method whose names aren't in every run. The other cases aren't part of it.
/// </param>
/// <param name="Outcomes">One for each run.</param>
public sealed record FlakyTest(string Test, bool ByMethod, IReadOnlyList<string> Outcomes);

/// <summary>Whether an image is kept after its check runs, and why.</summary>
/// <param name="ComparedBy">What decided: <see cref="Names"/> or <see cref="Methods"/>. Empty when nothing was compared.</param>
/// <param name="Changed">The ones that differ most come first.</param>
public sealed record ImageVerdict(
    bool Kept,
    string Reason,
    string ComparedBy,
    IReadOnlyList<ChangedMethod> Changed)
{
    public const string Names = "names";
    public const string Methods = "methods";
}

/// <summary>Which image the tests of a repository run in, what is in it, and when it can be trusted.</summary>
public static partial class ImageRules
{
    public const string ImageId = "image";
    public const string DotNetId = "image-dotnet";
    public const string AttemptId = "attempt-container";
    public const string CheckId = "image-check";
    public const string FlakyId = "flaky-test";

    /// <summary>The image with every SDK, which all repositories share.</summary>
    public const string SharedImage = "shared";

    /// <summary>How often the tests run before an image is kept.</summary>
    public const int CheckRuns = 3;

    /// <summary>Files that can name another package or SDK.</summary>
    private static readonly string[] PackageFileEndings = [".csproj", ".props", ".targets", ".sln", ".slnx"];

    private static readonly string[] PackageFiles =
        ["packages.lock.json", "packages.config", "nuget.config", "global.json"];

    private const string Passed = "Passed";
    private const string Failed = "Failed";
    private const string NotRun = "NotExecuted";

    /// <summary>The outcomes of a TRX file that mean the test ran and didn't pass.</summary>
    private static readonly string[] FailedOutcomes = [Failed, "Error", "Timeout", "Aborted"];

    private const int NamedTests = 3;
    private const int LongestTestName = 200;

    /// <summary>
    /// The SDK of each .NET version that an image gets when the repository names no exact one. The same as in
    /// the shared images, so that one version means one thing.
    /// </summary>
    public static IReadOnlyList<string> KnownSdks { get; } = ["10.0.405", "9.0.321", "8.0.428", "7.0.410", "6.0.428"];

    [Rule(RuleGroup.Environment, 11, ImageId, "Which image do the tests run in?",
        Steps =
        [
            "**On Linux:** an image of the repository's own, for this commit. It holds the " +
            ".NET versions below, the packages, the source and the compiled output. Its containers have no folder of the " +
            "host, and no network while tests run.",
            "**On Windows:** the shared image with every SDK, and the checkout as a folder that the container can " +
            "write to. `generate-tests` uses it too for a repository without a test project."
        ],
        Notes =
        [
            "When its own image can't be built or doesn't pass its check, the repository fails with the phase and the " +
            "reason. TestMap never takes the shared image instead.",
            "The image is saved and used again. Its name ends in a fingerprint of the recipe, so another .NET image or " +
            "another recipe gives another name. When only an image with another fingerprint is there, the repository fails " +
            "with `image_changed`, unless the setting `RebuildChanged` allows a new one.",
            "The coverage tools and Stryker aren't in it. Each has a layer of its own on top, which TestMap builds again when " +
            "the shared image has another version. [collection](#collection) says what that means for earlier results.",
            "Tools that nobody knows are never taken for the same ones. When the shared image has no label with its tools, " +
            "the repository fails with `image_tools` until `setup` has built it again.",
            "What a step runs is in no image either: the plan and the script go into each container when it starts.",
            "An experiment uses this image for the baseline of each method and for measuring every attempt. An agent itself " +
            "works in the image of its tool, as before, and only what it changed is measured here.",
            "An experiment doesn't start on a repository that got no image, because its attempts would then be measured in " +
            "another environment than its baseline."
        ],
        Recorded = "`environment_records`, and `image/<run>/image-check.json` in the output folder")]
    public static EnvironmentAnswer Image(
        EnvironmentInput input, ImageDotNet? dotnet, string? configuration, IReadOnlyList<TestTarget> targets)
    {
        if (input.RepositoryImage is not { } name)
            return Default(ImageId, SharedImage, "Only collect-tests and experiment use an image for each repository.");
        return dotnet == null
            ? Default(ImageId, SharedImage, "The repository needs Windows, which has no image for each repository yet.")
            : Default(ImageId, name(dotnet, configuration, targets.Select(x => x.Path).ToList()), "Built from this commit, and kept only if it passes its check.");
    }

    [Rule(RuleGroup.Environment, 12, DotNetId, "Which .NET versions are in a repository's own image?",
        Steps =
        [
            "**`global.json`** at the top of the repository, when it names an exact SDK.",
            "**CI:** the SDK that the `sdk` rule took from the job. An exact version is taken as it is. For one like " +
            "`8.0.x` it is the SDK of that .NET version in the shared image.",
            "**`global.json`** again, when it names less than an exact SDK, such as `9.0.0`: the SDK of that .NET version " +
            "in the shared image.",
            "**Default:** the newest SDK in the shared image, also when the version asked for isn't in it.",
            "**Also:** the SDK of the newest .NET that a project in the solutions targets, when that is newer. And for each " +
            "older .NET that a test project targets, its runtime without the SDK."
        ],
        Notes =
        [
            "A GitHub runner has newer SDKs of its own beside the one a job installs. That is why a job can build a " +
            "newer framework than its SDK knows, and why the image then gets a second SDK.",
            "The shared image has .NET 6 to 10. Tests for an older one run on the next newer that is in the image.",
            "The runtime of the newest .NET is always there, because the image starts from Microsoft's."
        ],
        Recorded = "`environment_records`")]
    public static ImageDotNet DotNet(EnvironmentInput input, EnvironmentAnswer sdk)
    {
        var named = GlobalJsonSdk.Read(Path.Combine(input.RepositoryDirectory, GlobalJsonSdk.FileName)).Version;
        var installed = sdk.Source == EnvironmentSources.Ci ? sdk.Value : string.Empty;
        // A CI job that works with a vague global.json shows which SDK that one accepts.
        var asked = IsExactSdk(named) || installed.Length == 0 ? named : installed;
        var reasons = new List<string>();

        string first;
        if (IsExactSdk(asked))
        {
            first = asked;
            reasons.Add($"The repository asks for SDK {asked}.");
        }
        else if (KnownSdk(MajorOf(asked)) is { } same)
        {
            first = same;
            reasons.Add($"The repository asks for SDK {Shorten(asked)}, which is {same} here.");
        }
        else
        {
            first = KnownSdks[0];
            reasons.Add(asked.Length == 0
                ? "The repository asks for no SDK, so this is the newest known."
                : $"The repository asks for SDK {Shorten(asked)}, which isn't known here, so this is the newest.");
        }

        var sdks = new List<string> { first };
        var newest = input.Projects.SelectMany(EnvironmentRules.FrameworksOf).Max(TargetFrameworks.DotNetMajor);
        if (newest > MajorOf(first))
        {
            if (KnownSdk(newest) is { } newer)
            {
                sdks.Add(newer);
                reasons.Add($"A project targets .NET {newest}, which needs a newer SDK.");
            }
            else
            {
                reasons.Add($"A project targets .NET {newest}, for which no SDK is known here.");
            }
        }

        var runtimes = new List<string>();
        var older = new List<int>();
        var tested = input.Projects
            .Where(x => x.BuildMetadata.IsTestProject)
            .SelectMany(EnvironmentRules.FrameworksOf)
            .Select(TargetFrameworks.DotNetMajor)
            .OfType<int>()
            .Distinct()
            .OrderDescending();
        foreach (var major in tested.Where(major => sdks.All(x => MajorOf(x) != major) && major != MajorOf(KnownSdks[0])))
        {
            if (KnownSdk(major) is { } known)
            {
                runtimes.Add(known);
                older.Add(major);
            }
            else
            {
                reasons.Add($"Tests target .NET {major}, which isn't known here, so they run on the next newer.");
            }
        }

        if (older.Count > 0) reasons.Add($"Tests also target .NET {string.Join(", ", older)}.");
        return new ImageDotNet(sdks, runtimes, string.Join(" ", reasons));
    }

    [Rule(RuleGroup.Environment, 13, AttemptId, "What does an attempt's container start from?",
        Steps =
        [
            "**The repository's own image:** every build, test run and mutation run gets a new container of it, with the " +
            "source and the compiled output of the commit. Only the files that the attempt changed, added or deleted are " +
            "changed in it.",
            "**No network**, unless a project file changed: a `.csproj`, `.props`, `.targets`, `.sln` or `.slnx` file, " +
            "`packages.lock.json`, `packages.config`, `nuget.config` or `global.json`. Then the container has one only while " +
            "`dotnet restore` runs, before the build and the tests.",
            "**In the shared image**, the container works in the checkout itself and has a network."
        ],
        Notes =
        [
            "What counts as changed is what git says, compared with the commit. Files that git ignores stay out, and the log " +
            "names ignored source files. So do build output, the folders of the agent tools, and links.",
            "The baseline of a method runs in the same way without any changed file, so a test that needs a network fails on " +
            "both sides.",
            "Without the network for new packages, an agent that adds one would always fail to build. The models change only " +
            "test files, so their attempts never have a network.",
            "A changed file gets a time after the build in the image, by Docker's clock. Otherwise the compiler could skip it.",
            "The build that checks a generated test starts at the top of the repository, like the build of the image. In the " +
            "shared image it starts in the project's folder."
        ],
        Recorded = "the log of the attempt")]
    public static bool NeedsPackages(IReadOnlyCollection<string> changedPaths)
    {
        return changedPaths.Any(path =>
        {
            var name = path[(path.LastIndexOf('/') + 1)..];
            return PackageFiles.Contains(name, StringComparer.OrdinalIgnoreCase) ||
                   PackageFileEndings.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);
        });
    }

    [Rule(RuleGroup.Outcome, 8, CheckId, "Is a repository's own image kept?",
        Steps =
        [
            "The tests run three times, each time in a new container without a network.",
            "**Not kept**, when a run finds no tests.",
            "**Kept**, when all three find the same tests: the same assembly, class and name with the arguments.",
            "**Kept with a warning**, when the names differ but all three find the same test methods: the same assembly, " +
            "class and method, without the arguments.",
            "**Not kept** otherwise. The repository then fails with the category `image_check`.",
            "**A saved image** has passed already. The tests run once in it, for the baseline, and have to find the same " +
            "test methods as when it was saved."
        ],
        Notes =
        [
            "The names of some tests change from run to run, for example with a random argument. That alone doesn't cost " +
            "a repository. The warning and `image-check.json` name the methods and how many cases each run found, so one " +
            "that finds far fewer in one run can be seen.",
            "The method comes from the result file. xUnit and MSTest write it there as it is. NUnit adds the arguments, which " +
            "TestMap takes off again, or writes a custom name in its place. When no method can be read, the whole " +
            "name is compared, and `image-check.json` counts those tests.",
            "A failing test doesn't matter here, because only names are compared. The results of each run are kept, " +
            "and the next rule reads them.",
            "The first of the three runs is also the baseline, so its coverage and results are the ones stored."
        ],
        Recorded = "`image/<run>/image-check.json` in the output folder; `images.yaml` beside the targets; a failure in `test_runs.failure_analysis`")]
    public static ImageVerdict Check(IReadOnlyList<IReadOnlyCollection<FoundTest>> runs)
    {
        if (runs.Count < CheckRuns)
            return NothingCompared($"The tests ran only {runs.Count} of {CheckRuns} times.");
        for (var i = 0; i < runs.Count; i++)
            if (runs[i].Count == 0)
                return NothingCompared($"Run {i + 1} without a network found no tests.");

        var names = runs.Select(run => run.Select(x => x.Name).ToHashSet(StringComparer.Ordinal)).ToList();
        if (names.All(names[0].SetEquals))
            return new ImageVerdict(
                true,
                $"All {runs.Count} runs without a network found the same {names[0].Count} tests.",
                ImageVerdict.Names,
                []);

        var methods = runs
            .Select(run => run
                .GroupBy(x => x.Method, StringComparer.Ordinal)
                .ToDictionary(x => x.Key, x => x.Select(y => y.Name).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal))
            .ToList();
        var changed = FindChanged(methods);
        for (var i = 1; i < methods.Count; i++)
        {
            var missing = methods[0].Keys.Except(methods[i].Keys).Order(StringComparer.Ordinal).ToList();
            var added = methods[i].Keys.Except(methods[0].Keys).Order(StringComparer.Ordinal).ToList();
            if (missing.Count == 0 && added.Count == 0) continue;

            var different = missing.Concat(added).ToHashSet(StringComparer.Ordinal);
            var unknown = runs[0].Concat(runs[i])
                .Where(x => !x.IsMethodKnown && different.Contains(x.Method))
                .Select(x => x.Method).Distinct(StringComparer.Ordinal).Count();
            return new ImageVerdict(
                false,
                $"Run {i + 1} found other test methods than run 1: {missing.Count} missing, {added.Count} new. " +
                $"Among them: {string.Join("; ", missing.Concat(added).Take(NamedTests).Select(Shorten))}." +
                (unknown == 0
                    ? string.Empty
                    : $" The result files don't say the method of {unknown} of them, so the whole name counted."),
                ImageVerdict.Methods,
                changed);
        }

        var otherNumber = changed.Count(x => x.Cases.Distinct().Count() > 1);
        return new ImageVerdict(
            true,
            $"All {runs.Count} runs without a network found the same {methods[0].Count} test methods, but not the same " +
            $"cases. Methods with other cases: {changed.Count}, and with another number of cases: {otherNumber}. Among " +
            $"them, with the cases of each run: {string.Join("; ", changed.Take(NamedTests).Select(Describe))}.",
            ImageVerdict.Methods,
            changed);
    }

    [Rule(RuleGroup.Outcome, 9, FlakyId, "Which of a repository's own tests are flaky?",
        Steps =
        [
            "**Flaky**, when a test passes in one of the three check runs of the image and fails in another.",
            "**By its name**, when every run has that name. So each case of a test with arguments counts for itself.",
            "**By its method**, when the names of some cases change from run to run, such as with a random argument. Only " +
            "those cases are judged, and together: all of them pass in one run, and one fails in another."
        ],
        Notes =
        [
            "There is no score. A test that is skipped in one run isn't flaky for that, and one that fails every time " +
            "is failing, not flaky.",
            "Three runs miss a test that fails rarely, so a paper should say \"flaky in three runs\".",
            "The list belongs to its three runs, not to the image. Checking the same image again can give another list.",
            "The runs have no network. A test that needs one fails each time, and isn't flaky here.",
            "The tasks `remove-smell` and `reduce-tests` leave out a flaky test, and [redundant tests](#redundant-test) aren't judged " +
            "by it. Nothing else is decided by it: the test still counts in the baseline as the first run found it."
        ],
        Recorded = "`flakyTests` in `image/<run>/image-check.json`; `flaky` in `images.yaml` beside the targets")]
    public static IReadOnlyList<FlakyTest> Flaky(IReadOnlyList<IReadOnlyCollection<FoundTest>> runs)
    {
        var names = runs.Select(run => run.Select(x => x.Name).ToHashSet(StringComparer.Ordinal)).ToList();
        return runs
            .SelectMany((run, index) => run.Select(x =>
            {
                // A name that is missing in a run can't be followed through the runs, but its method can.
                var byMethod = names.Any(known => !known.Contains(x.Name));
                return (Run: index, Key: (Test: byMethod ? x.Method : x.Name, ByMethod: byMethod), x.Outcome);
            }))
            // Both parts, because a case can have the name of its method.
            .GroupBy(x => x.Key)
            .Select(test => new FlakyTest(test.Key.Test, test.Key.ByMethod, Enumerable.Range(0, runs.Count)
                .Select(run => Summarize(test.Where(x => x.Run == run).Select(x => x.Outcome).ToList()))
                .ToList()))
            .Where(x => x.Outcomes.Contains(Passed) && x.Outcomes.Contains(Failed))
            .OrderBy(x => x.Test, StringComparer.Ordinal)
            .ThenBy(x => x.ByMethod)
            .ToList();
    }

    /// <summary>One failing case makes the whole test fail in that run. Skipped cases say nothing.</summary>
    private static string Summarize(IReadOnlyCollection<string> outcomes)
    {
        if (outcomes.Any(x => FailedOutcomes.Contains(x))) return Failed;
        return outcomes.Contains(Passed) ? Passed : NotRun;
    }

    private static List<ChangedMethod> FindChanged(IReadOnlyList<Dictionary<string, HashSet<string>>> runs)
    {
        return runs.SelectMany(x => x.Keys).Distinct(StringComparer.Ordinal)
            .Where(method => runs.Any(run =>
                !run.TryGetValue(method, out var cases) ||
                !runs[0].TryGetValue(method, out var first) ||
                !cases.SetEquals(first)))
            .Select(method => new ChangedMethod(
                method, runs.Select(run => run.TryGetValue(method, out var cases) ? cases.Count : 0).ToList()))
            .OrderBy(x => (double)x.Cases.Min() / x.Cases.Max())
            .ThenBy(x => x.Method, StringComparer.Ordinal)
            .ToList();
    }

    private static string Describe(ChangedMethod method)
    {
        return $"{Shorten(method.Method)} ({string.Join(", ", method.Cases)})";
    }

    private static ImageVerdict NothingCompared(string reason)
    {
        return new ImageVerdict(false, reason, string.Empty, []);
    }

    /// <summary>A version that the .NET install script can fetch as it is. Nothing else in it but numbers.</summary>
    internal static bool IsExactSdk(string version)
    {
        return ExactSdk().IsMatch(version);
    }

    internal static int? MajorOf(string version)
    {
        var match = LeadingNumber().Match(version);
        return match.Success ? int.Parse(match.Groups[1].Value) : null;
    }

    internal static EnvironmentAnswer DotNetAnswer(ImageDotNet? versions)
    {
        if (versions == null)
            return Default(DotNetId, "every version of the shared image", "The repository has no image of its own.");

        var value = $"SDK {string.Join(", ", versions.Sdks)}";
        if (versions.RuntimesOf.Count > 0) value += $"; runtime of SDK {string.Join(", ", versions.RuntimesOf)}";
        return Default(DotNetId, value, versions.Reason);
    }

    private static string? KnownSdk(int? major)
    {
        return KnownSdks.FirstOrDefault(x => MajorOf(x) == major);
    }

    private static string Shorten(string value)
    {
        return value.Length <= LongestTestName ? value : value[..LongestTestName] + "…";
    }

    private static EnvironmentAnswer Default(string question, string value, string reason)
    {
        return new EnvironmentAnswer(question, value, EnvironmentSources.Default, string.Empty, null, reason);
    }

    [GeneratedRegex(@"\A[0-9]{1,2}\.[0-9]\.[1-9][0-9]{2}(?:-(?:preview|rc)\.[0-9]{1,2}\.[0-9]{1,6}\.[0-9]{1,6})?\z")]
    private static partial Regex ExactSdk();

    [GeneratedRegex(@"\A([0-9]{1,2})(?:\.|\z)")]
    private static partial Regex LeadingNumber();
}
