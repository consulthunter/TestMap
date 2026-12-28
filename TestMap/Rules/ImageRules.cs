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

/// <summary>Whether an image is kept after its check runs, and why not.</summary>
public sealed record ImageVerdict(bool Kept, string Reason);

/// <summary>Which image the tests of a repository run in, what is in it, and when it can be trusted.</summary>
public static partial class ImageRules
{
    public const string ImageId = "image";
    public const string DotNetId = "image-dotnet";
    public const string CheckId = "image-check";

    /// <summary>The image with every SDK, which all repositories share.</summary>
    public const string SharedImage = "shared";

    /// <summary>How often the tests run before an image is kept.</summary>
    public const int CheckRuns = 3;

    private const int NamedTests = 3;
    private const int LongestTestName = 200;

    /// <summary>
    /// The SDK of each .NET version that an image gets when the repository names no exact one. The same as in
    /// the shared images, so that one version means one thing.
    /// </summary>
    public static IReadOnlyList<string> KnownSdks { get; } = ["10.0.405", "9.0.321", "8.0.428", "7.0.410", "6.0.428"];

    [Rule(RuleGroup.Environment, 9, ImageId, "Which image do the tests run in?",
        Steps =
        [
            "**`collect-tests` on Linux:** an image of the repository's own, for this commit. It holds the .NET versions " +
            "below, the packages, the source and the compiled output. Its containers have no network and no folder of " +
            "the host.",
            "**Everything else:** the shared image with every SDK, and the checkout as a folder that the container can " +
            "write to. That is every run on Windows, and every run of `experiment` and `generate-tests`."
        ],
        Notes =
        [
            "When its own image can't be built or doesn't pass its check, the repository fails with the phase and the " +
            "reason. TestMap never takes the shared image instead.",
            "So a repository's results in `collect-tests` and in `experiment` come from different images until " +
            "experiments start from the same one ([#49](https://github.com/consulthunter/testmap/issues/49))."
        ],
        Recorded = "`environment_records`, and `image/<run>/image-check.json` in the output folder")]
    public static EnvironmentAnswer Image(EnvironmentInput input, bool windows)
    {
        if (input.RepositoryImage is not { } name)
            return Default(ImageId, SharedImage, "Only collect-tests builds an image for each repository.");
        return windows
            ? Default(ImageId, SharedImage, "The repository needs Windows, which has no image for each repository yet.")
            : Default(ImageId, name, "Built from this commit, and kept only if it passes its check.");
    }

    [Rule(RuleGroup.Environment, 10, DotNetId, "Which .NET versions are in a repository's own image?",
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

    [Rule(RuleGroup.Outcome, 7, CheckId, "Is a repository's own image kept?",
        Steps =
        [
            "The tests run three times, each time in a new container without a network.",
            "**Kept**, when every run finds tests and all three find the same ones.",
            "**Not kept** otherwise. The repository then fails with the category `image_check`."
        ],
        Notes =
        [
            "A test is its assembly, class and name with the arguments. A test whose name changes from run to run, such " +
            "as one with a random argument, keeps an image from passing.",
            "A failing test doesn't matter here, because only the names are compared. The results of each run are kept, " +
            "to find flaky tests later ([#50](https://github.com/consulthunter/testmap/issues/50)).",
            "The first of the three runs is also the baseline, so its coverage and results are the ones stored."
        ],
        Recorded = "`image/<run>/image-check.json` in the output folder; a failure in `test_runs.failure_analysis`")]
    public static ImageVerdict Check(IReadOnlyList<IReadOnlySet<string>> runs)
    {
        if (runs.Count < CheckRuns)
            return new ImageVerdict(false, $"The tests ran only {runs.Count} of {CheckRuns} times.");

        for (var i = 0; i < runs.Count; i++)
            if (runs[i].Count == 0)
                return new ImageVerdict(false, $"Run {i + 1} without a network found no tests.");

        for (var i = 1; i < runs.Count; i++)
        {
            var missing = runs[0].Except(runs[i]).Order(StringComparer.Ordinal).ToList();
            var added = runs[i].Except(runs[0]).Order(StringComparer.Ordinal).ToList();
            if (missing.Count == 0 && added.Count == 0) continue;
            return new ImageVerdict(false,
                $"Run {i + 1} found other tests than run 1: {missing.Count} missing, {added.Count} new. " +
                $"Among them: {string.Join("; ", missing.Concat(added).Take(NamedTests).Select(Shorten))}.");
        }

        return new ImageVerdict(true, $"All {runs.Count} runs without a network found the same {runs[0].Count} tests.");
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
