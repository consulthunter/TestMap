using System.Globalization;

namespace TestMap.Rules;

/// <summary>The last baseline of a repository, as the database has it.</summary>
/// <param name="Key">What it was measured with, from <see cref="CollectionRules.Key"/>.</param>
/// <param name="Answers">The answers about its environment, by question.</param>
/// <param name="Problem">Why its results aren't complete, or empty.</param>
public sealed record CollectedResults(
    string RunId,
    string Key,
    IReadOnlyDictionary<string, string> Answers,
    string Problem);

/// <summary>Whether the results of an earlier collection still stand.</summary>
public static class CollectionRules
{
    public const string CollectionId = "collection";

    /// <summary>The question under which <see cref="Key"/> is stored, beside the answers about the environment.</summary>
    public const string KeyId = "collection-key";

    /// <summary>
    /// Everything besides the answers about the environment that can change a baseline. Two runs with the same text can use
    /// each other's results.
    /// </summary>
    /// <param name="imageId">
    /// Docker's id. It stands for the commit, the packages and the .NET versions.
    /// </param>
    /// <param name="tools">The versions of Stryker and the coverage tools, which are layers on top of the image.</param>
    /// <param name="build">Of TestMap itself, since that reads the reports and maps them to methods.</param>
    public static string Key(string imageId, string tools, int strykerConcurrency, string build)
    {
        return $"{MeasuredWith(imageId, tools, strykerConcurrency)}; testmap={build}";
    }

    /// <summary>
    /// What has to be the same for every attempt of an experiment. Without the build of TestMap, so that an update which
    /// changes no rule doesn't end an experiment that has been running for days.
    /// </summary>
    /// <param name="image">Docker's id, or <c>shared</c>.</param>
    public static string MeasuredWith(string image, string tools, int strykerConcurrency)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"image={image}; tools={tools}; stryker-concurrency={strykerConcurrency}; rules={RuleVersions.All}");
    }

    [Rule(RuleGroup.Environment, 17, CollectionId, "Are the results of an earlier collection used again?",
        Steps =
        [
            "**`collect-tests`:** never. It always runs the tests and mutation testing.",
            "**`experiment`, no:** when the repository has no saved image, or runs in the shared one.",
            "**`experiment`, no:** when anything differs from the last baseline in the database: the image by its id, which " +
            "stands for the commit, the packages and .NET; the versions of Stryker and the coverage tools; an answer about the " +
            "environment, such as the framework, what is tested or what is mutated; the setting `StrykerConcurrency`; the versions of the rules; or " +
            "the build of TestMap.",
            "**`experiment`, no:** when that baseline failed, or lacks test results, usable coverage or one of the reports that " +
            "mutation testing should leave.",
            "**Yes** otherwise. No test runs again, and no mutant.",
            "**An experiment that goes on** skips the attempts that are done. It stops with an error when they were measured " +
            "with another image, other tools, another `StrykerConcurrency` or other rules, because one experiment can't mix " +
            "the two. Start it under another `ExperimentSeriesId` or `ResumeRunId` then."
        ],
        Notes =
        [
            "The baseline can come from `collect-tests` or from an earlier start of the experiment.",
            "Some tests may fail in it. That is a result, not a reason to run them again.",
            "The setting for concurrency counts because more sessions at once can make a mutant time out.",
            "After an update of TestMap, the first start of an experiment collects once more. One that is resumed keeps showing " +
            "the models the baseline that its group started from.",
            "When Stryker gives no report for a repository, every start tries again."
        ],
        Recorded = "`environment_records`: the run that the results come from, and in `collection-key` what it was measured " +
                   "with. `candidate_baselines.stable_key`: the same for an experiment")]
    public static (bool CanReuse, string Reason) Reuse(
        CollectedResults? earlier, IReadOnlyList<EnvironmentAnswer> answers, string key)
    {
        if (earlier == null) return (false, "The database has no complete collection.");
        if (earlier.Problem.Length > 0) return (false, earlier.Problem);
        foreach (var answer in answers)
            if (!earlier.Answers.TryGetValue(answer.Question, out var value) || value != answer.Value)
                return (false, $"The answer about {answer.Question} is another one now.");
        if (earlier.Key != key)
            return (false, $"It was measured with other things. Then: {earlier.Key}. Now: {key}.");
        return (true, $"Same commit, image, tools and settings as in the run {earlier.RunId}.");
    }
}
