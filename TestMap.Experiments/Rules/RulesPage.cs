using System.Text;
using TestMap.Experiments.Tasks;
using TestMap.Models.Configuration;
using TestMap.Models.Experiment;
using TestMap.Rules;

namespace TestMap.Experiments.Rules;

/// <summary>
/// Writes Docs/reference/rules.md from the rules. A unit test fails when the page in the repository is another one, and
/// writes it when TESTMAP_UPDATE_DOCS is set to 1.
/// </summary>
public static class RulesPage
{
    public const string FilePath = "Docs/reference/rules.md";

    private const string Intro = """
                                 # Rules

                                 Which methods and projects count as tests, which environment they run in, which methods an experiment
                                 chooses, and what is reported about a run and a test. A rule here is a decision that can change a result.

                                 This page is written from the code: each rule's text stands beside the function that decides, in a `[Rule]`
                                 attribute. Don't edit the page. Change the text there, then run the unit tests with `TESTMAP_UPDATE_DOCS=1`,
                                 which writes it again.
                                 """;

    private const string Tests = """
                                 TestMap asks the project itself: the compiler for what an attribute is, and MSBuild for the project as it is
                                 after all its imported files. No setting names a framework or an attribute.
                                 """;

    private const string Environment = """
                                       Every question is asked in the same order, and the first source with an answer wins:

                                       1. the project's own **CI** file,
                                       2. the **files of the repository**, such as `global.json` and the project files,
                                       3. a **default**.

                                       [ci-job](#ci-job) chooses one job from the workflow files, and the other questions ask that job. What the job
                                       doesn't say, or can't be read for certain, comes from the second or the third source, with the reason.

                                       The answers are saved before the first run, one row for each question, in the table `environment_records`:
                                       the value, the source (`ci`, `global.json`, `project file` or `default`), the file and the line, and the
                                       reason in words. The log has them too, and `project-validation.csv` of `collect-tests` has them in the column
                                       `Environment`.
                                       """;

    private const string Selection = "An experiment asks these for every repository, after its own tests have run.";

    private const string Outcome = "These read the log and the measurements of a run.";

    private const string Tasks = """
                                 A task is what models and agents are asked to do. It says what it works on, what makes one of those eligible,
                                 what an attempt may change, and when it succeeded. Each is defined once, in `TestMap.Experiments/Tasks`,
                                 and a config only [picks it by its name](../CONFIG.md#tasks). So success means the same in every study, and for models and agents.

                                 The name is saved with each experiment, each item of it, each thing that was looked at, each saved list and each
                                 row of the results, always as `task`.
                                 """;

    public static string Write()
    {
        var page = new StringBuilder();
        page.Append(Intro).Append("\n\n## Contents\n\n");
        foreach (var group in RuleCatalog.All.GroupBy(x => x.Rule.Group))
            page.Append($"- **{TitleOf(group.Key)}:** ")
                .AppendJoin(", ", group.Select(x => $"[{x.Rule.Id}](#{x.Rule.Id})"))
                .Append('\n');
        page.Append("- **[Tasks](#tasks):** ")
            .AppendJoin(", ", TaskCatalog.BuiltIn.All.Select(x => $"[{x.Name}](#{x.Name})"))
            .Append('\n');
        page.Append("- [Known failure messages](#known-failure-messages)\n- [Versions](#versions)\n");

        foreach (var group in RuleCatalog.All.GroupBy(x => x.Rule.Group))
        {
            page.Append($"\n## {TitleOf(group.Key)}\n\n{IntroOf(group.Key)}\n");
            foreach (var entry in group) WriteRule(page, entry);
        }

        WriteTasks(page);
        WriteKnownFailures(page);
        WriteVersions(page);
        return page.ToString().Replace("\r\n", "\n");
    }

    private static void WriteRule(StringBuilder page, RuleEntry entry)
    {
        page.Append($"\n### {entry.Rule.Id}\n\n**{entry.Rule.Question}**\n\n");
        for (var index = 0; index < entry.Rule.Steps.Length; index++)
            page.Append($"{index + 1}. {entry.Rule.Steps[index]}\n");
        if (entry.Rule.Notes.Length > 0) page.Append('\n');
        foreach (var note in entry.Rule.Notes) page.Append($"- {note}\n");
        page.Append($"\nSaved in: {entry.Rule.Recorded}. Decided by: `{entry.Function}`.\n");
    }

    private static void WriteTasks(StringBuilder page)
    {
        page.Append($"\n## Tasks\n\n{Tasks}\n");
        foreach (var task in TaskCatalog.BuiltIn.All)
        {
            page.Append($"\n### {task.Name}\n\n**{task.Description.Summary}**\n\n");
            page.Append($"- **Works on:** {NameOf(task.WorksOn)}.\n");
            page.Append($"- **Can be chosen:** {task.Description.Candidates}\n");
            page.Append($"- **An attempt may change:** {task.Description.Changes}\n");
            page.Append($"- **It succeeded when:** {task.Description.Success}\n");
            page.Append("- **Settings for choosing that it uses:** ")
                .AppendJoin(", ", task.CandidateSettings.Order().SelectMany(NamesOf).Select(x => $"`{x}`"))
                .Append(".\n");
            page.Append($"- **In:** {(task.OnlyInExperiments ? "experiments only" : "experiments and `generate-tests`")}.\n");
            page.Append($"\nDecided by: `{task.GetType().Name}`.\n");
        }
    }

    private static string NameOf(SubjectKind subject)
    {
        return subject switch
        {
            SubjectKind.Method => "a method",
            SubjectKind.Test => "a test",
            SubjectKind.TestGroup => "a group of tests",
            SubjectKind.Bug => "a known bug",
            _ => throw new ArgumentOutOfRangeException(nameof(subject), subject, null)
        };
    }

    private static string[] NamesOf(CandidateSetting setting)
    {
        return setting switch
        {
            CandidateSetting.SelectionStrategy => [nameof(ExperimentConfig.CandidateSelectionStrategy)],
            CandidateSetting.CoverageThreshold =>
                [nameof(ExperimentConfig.MinCoverageThreshold), nameof(ExperimentConfig.MaxCoverageThreshold)],
            CandidateSetting.Gaps => [nameof(ExperimentConfig.CandidateGaps)],
            CandidateSetting.Smells => [nameof(ExperimentConfig.CandidateSmells)],
            _ => throw new ArgumentOutOfRangeException(nameof(setting), setting, null)
        };
    }

    private static void WriteKnownFailures(StringBuilder page)
    {
        page.Append("\n## Known failure messages\n\n");
        page.Append("Read from top to bottom. The first row with a message in the log wins, in any letter case.\n\n");
        page.Append("| Stage | Category | Messages |\n|---|---|---|\n");
        foreach (var failure in KnownFailures.All)
            page.Append($"| `{failure.Stage}` | `{failure.Category}` | ")
                .AppendJoin(", ", failure.Messages.Select(message => $"`{message.Replace("|", "\\|")}`"))
                .Append(" |\n");
    }

    private static void WriteVersions(StringBuilder page)
    {
        page.Append("\n## Versions\n\n");
        page.Append("Each group has a version, which goes up when one of its rules decides differently. Every run and ");
        page.Append("every experiment is saved with all of them, as `rules_version` in `test_runs`, ");
        page.Append("`experiment_runs` and the manifest beside the results. An experiment has the version of its task too, and ");
        page.Append("can't go on when that has changed. A run of tests doesn't, because a task changes nothing about it.\n\n");
        page.Append("| Rules | Version |\n|---|---|\n");
        foreach (var group in Enum.GetValues<RuleGroup>())
            page.Append($"| {TitleOf(group)} | `{RuleVersions.For(group)}` |\n");
        page.Append($"| The code analysis | `{RuleVersions.Analysis}` |\n");
        page.Append($"| [Assertions and how strong they are](../ASSERTIONS.md) | `{Models.Testing.AssertionCounts.RulesVersion}` |\n");
        foreach (var task in TaskCatalog.BuiltIn.All)
            page.Append($"| The task [{task.Name}](#{task.Name}) | `{TaskVersions.NameOf(task)}` |\n");
    }

    private static string TitleOf(RuleGroup group)
    {
        return group switch
        {
            RuleGroup.Tests => "Finding tests",
            RuleGroup.Environment => "Environment",
            RuleGroup.Selection => "Choosing methods",
            RuleGroup.Outcome => "Results",
            _ => throw new ArgumentOutOfRangeException(nameof(group), group, null)
        };
    }

    private static string IntroOf(RuleGroup group)
    {
        return group switch
        {
            RuleGroup.Tests => Tests,
            RuleGroup.Environment => Environment,
            RuleGroup.Selection => Selection,
            RuleGroup.Outcome => Outcome,
            _ => throw new ArgumentOutOfRangeException(nameof(group), group, null)
        };
    }
}
