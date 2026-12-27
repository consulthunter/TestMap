using System.Text;
using TestMap.Models.Code;

namespace TestMap.Rules;

/// <summary>Which job of the project's own CI says how its tests run.</summary>
public static class CiRules
{
    public const string JobId = "ci-job";
    public const string TestProjectsId = "ci-test-projects";
    public const string NoJob = "none";

    private const int MostReasons = 6;

    [Rule(RuleGroup.Environment, 2, JobId, "Which job of the project's CI is followed?",
        Steps =
        [
            "Only a job of a GitHub Actions workflow that runs `dotnet test` can be followed. It has to run at least " +
            "**one** test project that TestMap found, with a command that TestMap can read.",
            "A command doesn't count when its filter picks tests, such as `Category=Fast`. A filter that only leaves " +
            "tests out, such as `Category!=Slow`, is fine.",
            "Of several such jobs, the one that runs the **most** of those test projects. This comes before the " +
            "system: a job on Windows that runs more of them wins over one on Linux.",
            "Among those that run equally many: one on Linux, then one that runs for a push or a pull request, then one without an " +
            "open condition, then one without a filter, then the one whose SDK can be read.",
            "Of the combinations of a matrix, the one with the newest framework and then the newest SDK. What is " +
            "still equal goes by the order of the files.",
            "**Default:** `none`. The reason then says where the search ended."
        ],
        Notes =
        [
            "A job that leaves test projects out is followed too. [ci-test-projects](#ci-test-projects) counts them.",
            "TestMap follows the repository's own reusable workflows and composite actions. It doesn't read scripts, " +
            "other CI systems or workflows of other repositories, and names those it meets in the reason.",
            "Values from the matrix, `env`, inputs, `defaults` and `working-directory` are filled in. A value that " +
            "comes from anywhere else, such as a secret, an earlier step or a loop, is never guessed.",
            "The workflow files are only read. Nothing in them is run.",
            "Whether a filter leaves out only a few tests isn't counted. A filter that only takes away is " +
            "trusted to do so."
        ],
        Recorded = "`environment_records`, with the line of the `dotnet test`")]
    public static CiChoice Job(EnvironmentInput input)
    {
        var tested = input.Projects.Where(x => x.BuildMetadata.IsTestProject).ToList();
        var testProjects = tested
            .Select(x => Path.GetRelativePath(input.RepositoryDirectory, x.FilePath).Replace('\\', '/'))
            .ToList();
        if (testProjects.Count == 0) return None("No test project was found.");

        var usable = new List<CiChoice>();
        var problems = new List<string>();
        foreach (var job in input.Ci.Jobs)
        {
            var commands = job.Commands.Where(x => x.Problem.Length == 0).ToList();
            var leftOut = testProjects
                .Except(commands.SelectMany(x => x.Projects), StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (leftOut.Count < testProjects.Count)
            {
                usable.Add(Choose(job, commands, tested, leftOut));
                continue;
            }

            problems.AddRange(job.Commands.Where(x => x.Problem.Length > 0).Select(x => $"{x.Place}: {x.Problem}."));
            if (commands.Count > 0)
                problems.Add($"{commands[0].Place}: the job runs none of the test projects that TestMap found.");
        }

        if (usable.Count == 0)
        {
            var reasons = problems.Concat(input.Ci.Notes).Distinct().ToList();
            return None(reasons.Count <= MostReasons
                ? string.Join(' ', reasons)
                : $"{string.Join(' ', reasons.Take(MostReasons))} And {reasons.Count - MostReasons} more.");
        }

        return usable
            .OrderBy(x => x.LeftOut.Count)
            .ThenBy(x => x.Job!.System != EnvironmentRules.Linux)
            .ThenBy(x => !x.Job!.RunsOnChanges)
            .ThenBy(x => x.Job!.HasOpenCondition)
            .ThenBy(x => x.Filter.Length > 0)
            .ThenBy(x => x.Job!.SdkProblem.Length > 0 || x.Job.Sdks.Count == 0)
            .ThenByDescending(x => TargetFrameworks.Rank(x.Framework))
            .ThenByDescending(x => NewestSdk(x.Job!.Sdks), SdkOrder.Instance)
            .First();
    }

    [Rule(RuleGroup.Environment, 3, TestProjectsId, "How many of the test projects does that job run?",
        Steps =
        [
            "**CI:** a count such as `1 of 3`: the test projects that the job runs with a command that TestMap can " +
            "read, of all that TestMap found. The reason names the others.",
            "**Default:** `0 of 3`, when no job is followed."
        ],
        Notes =
        [
            "The baseline still runs **every** test project in the solutions. So those that the job leaves out get " +
            "that job's settings too.",
            "When some are left out, the log has a warning."
        ],
        Recorded = "`environment_records`")]
    public static EnvironmentAnswer TestProjects(EnvironmentInput input, CiChoice ci)
    {
        var all = input.Projects.Count(x => x.BuildMetadata.IsTestProject);
        if (ci.Job == null)
            return new EnvironmentAnswer(
                TestProjectsId, $"0 of {all}", EnvironmentSources.Default, string.Empty, null, "No CI job is followed.");

        var reason = new StringBuilder("The job runs every test project.");
        if (ci.LeftOut.Count > 0)
        {
            reason.Clear();
            reason.Append($"The job leaves out {string.Join(", ", ci.LeftOut)}. The baseline runs every test project, with the job's settings.");
            foreach (var command in ci.Job.Commands.Where(x => x.Problem.Length > 0))
                reason.Append($" Not read: {command.Place}: {command.Problem}.");
        }

        return new EnvironmentAnswer(
            TestProjectsId,
            $"{all - ci.LeftOut.Count} of {all}",
            EnvironmentSources.Ci,
            ci.Answer.File,
            ci.Answer.Line,
            reason.ToString());
    }

    /// <summary>The newest of the versions as they are written. <c>8.x</c> is newer than <c>8.0.x</c>.</summary>
    public static string NewestSdk(IReadOnlyList<string> versions)
    {
        return versions.Order(SdkOrder.Instance).LastOrDefault() ?? string.Empty;
    }

    private static CiChoice Choose(
        CiTestJob job,
        List<CiTestCommand> commands,
        List<CSharpProjectModel> tested,
        List<string> leftOutProjects)
    {
        // The commands of a job can differ. What they don't share isn't one setting for the whole run.
        var configurations = commands.Select(x => x.Configuration).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var filters = job.Commands.Any(x => x.Problem.Length > 0)
            ? [string.Empty]
            : commands.Select(x => x.Filter).Distinct().ToList();
        var frameworks = commands.Select(x => x.Framework).Where(x => x.Length > 0).ToList();
        var shared = frameworks
            .Where(x => tested.All(y => EnvironmentRules.FrameworksOf(y).Contains(x, StringComparer.OrdinalIgnoreCase)))
            .ToList();
        var framework = TargetFrameworks.Newest(shared.Count > 0 ? shared : frameworks);

        var reason = new StringBuilder($"The job {job.Name} runs ");
        reason.Append(leftOutProjects.Count > 0
            ? $"{tested.Count - leftOutProjects.Count} of {tested.Count} test projects"
            : tested.Count == 1 ? "the test project" : $"all {tested.Count} test projects");
        reason.Append(commands.Count == 1 ? "." : $" with {commands.Count} commands.");
        if (job.CalledFrom.Length > 0) reason.Append($" {job.CalledFrom} calls it.");
        if (job.HasOpenCondition) reason.Append(" It has a condition that depends on the event or an earlier job.");
        if (!job.RunsOnChanges) reason.Append(" It doesn't run for a push or a pull request.");
        if (filters.Count > 1) reason.Append(" Its commands have different filters, so none is used.");
        if (configurations.Count > 1) reason.Append(" Its commands have different configurations, so none is used.");
        var leftOut = commands.SelectMany(x => x.LeftOut).Distinct().ToList();
        if (leftOut.Count > 0) reason.Append($" Not used: {string.Join(", ", leftOut)}.");

        var place = commands[0].Place;
        return new CiChoice(
            new EnvironmentAnswer(JobId, job.Name, EnvironmentSources.Ci, place.File, place.Line, reason.ToString()),
            job,
            commands.FirstOrDefault(x => x.Framework.Length > 0 && x.Framework == framework) ?? commands[0],
            framework ?? string.Empty,
            configurations.Count == 1 ? configurations[0] : string.Empty,
            filters.Count == 1 ? filters[0] : string.Empty,
            leftOutProjects);
    }

    private static CiChoice None(string reason)
    {
        return new CiChoice(
            new EnvironmentAnswer(JobId, NoJob, EnvironmentSources.Default, string.Empty, null, reason),
            null, null, string.Empty, string.Empty, string.Empty, []);
    }

    private sealed class SdkOrder : IComparer<string>
    {
        public static readonly SdkOrder Instance = new();

        public int Compare(string? x, string? y)
        {
            var first = Parts(x);
            var second = Parts(y);
            for (var i = 0; i < 3; i++)
                if (first[i] != second[i]) return first[i].CompareTo(second[i]);
            return 0;
        }

        private static int[] Parts(string? version)
        {
            var parts = (version ?? string.Empty).Split('-')[0].Split('.');
            return Enumerable.Range(0, 3)
                .Select(i => i >= parts.Length ? parts[0].Length == 0 ? -1 : int.MaxValue
                    : int.TryParse(parts[i], out var number) ? number
                    : parts[i].Length == 3 && int.TryParse(parts[i][..1], out var band) ? band * 100 + 99
                    : i == 0 ? -1 : int.MaxValue)
                .ToArray();
        }
    }
}

/// <summary>The job that is followed, and what its commands agree on. Everything but the answer is empty without one.</summary>
/// <param name="Command">The command that the framework comes from, or the first.</param>
/// <param name="LeftOut">The test projects that the job doesn't run, from the top of the repository.</param>
public sealed record CiChoice(
    EnvironmentAnswer Answer,
    CiTestJob? Job,
    CiTestCommand? Command,
    string Framework,
    string Configuration,
    string Filter,
    IReadOnlyList<string> LeftOut);
