using Microsoft.EntityFrameworkCore;
using TestMap.Experiments.Rules;
using TestMap.Experiments.Selection;
using TestMap.Generation;
using TestMap.Models.Code;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef;
using TestMap.Services.StaticAnalysis.Enrichment;
using TestMap.Services.TestExecution.Images;

namespace TestMap.Experiments.Tasks;

/// <summary>Has an existing test changed, so that it loses a smell and nothing else.</summary>
public sealed class RemoveSmellTask : ITaskDefinition
{
    public string Name => TaskNames.RemoveSmell;
    public int Version => 1;

    public TaskDescription Description { get; } = new(
        "Change an existing test so that a test smell goes away, and everything that it checks stays.",
        "A test with one of the smells that `CandidateSmells` names, that [smell-candidate](#smell-candidate) lets through.",
        "That test and its test class. A model's answer takes the place of the test, and can add helper methods and further tests. " +
        "An agent is told to leave everything else alone, and `only-test-class` says whether it did.",
        "Every test passes, the smell is gone, and no test, covered line or killed mutant is lost: [smell-outcome](#smell-outcome).");

    public SubjectKind WorksOn => SubjectKind.Test;
    public bool OnlyInExperiments => true;

    public IReadOnlySet<CandidateSetting> CandidateSettings { get; } = new HashSet<CandidateSetting> { CandidateSetting.Smells };

    public TaskChanges MayChange { get; } = new(
        TestActionExecutorMode.ReplaceTest,
        new HashSet<TestGenerationApproach> { TestGenerationApproach.Naive },
        "change the target test so that what is wrong with it goes away, and it still checks everything that it checks now.",
        "Change only the target test and its test class. Do not delete or rename a test, and do not change production code.",
        [
            "Change only the target test and its test class.",
            "Do not delete or rename a test.",
            "Do not take out a check: the tests together have to find every mistake that they find now.",
            "Do not bring in another test smell.",
            "Do not change production code or project files."
        ]);

    public string NotFoundReason => "it has none of the smells that CandidateSmells names, or it is no test.";

    public async Task<IReadOnlyList<CandidateMethod>> FindCandidatesAsync(
        CandidateSearch search, CancellationToken cancellationToken = default)
    {
        var chosen = Chosen(search.Config);
        var tests = await (
                from smell in search.Database.TestSmells.AsNoTracking()
                join test in search.Database.Members.AsNoTracking() on smell.MemberId equals test.Id
                where chosen.Contains(smell.SmellId) && test.IsTestMember && test.Kind == "method" &&
                      test.OriginKind == MemberOrigin.Baseline
                select new { test.Id, test.Name, test.Signature })
            .Distinct()
            .ToListAsync(cancellationToken);
        var ids = tests.Select(x => x.Id).ToList();
        var methods = await LinkedMethods.LoadAsync(search.Database, ids, cancellationToken);

        return tests
            .OrderBy(x => x.Signature, StringComparer.Ordinal)
            .ThenBy(x => x.Id)
            .Select(test =>
            {
                var method = methods.Find(test.Id);
                var candidate = LinkedMethods.Describe(method);
                candidate.SubjectKind = SubjectKind.Test;
                candidate.ExistingTestMemberId = test.Id;
                candidate.ExistingTestMethodName = test.Name;
                if (method == null)
                    candidate.LeftOutBecause = TestChangeRules.IneligibilityReason(false, string.Empty, string.Empty, false);
                return candidate;
            })
            .ToList();
    }

    public string IneligibilityReason(CandidateFacts candidate)
    {
        return TestChangeRules.IneligibilityReason(
            candidate.Candidate.MemberId > 0, candidate.BaselineRunId, candidate.ExistingTestOutcome,
            candidate.ExistingTestIsFlaky);
    }

    public async Task<TestChange?> DescribeChangeAsync(
        ExperimentConfig config, TestMapDbContext database, KnownFlakyTests flaky, CandidateMethod candidate,
        CancellationToken cancellationToken = default)
    {
        var chosen = Chosen(config);
        var id = candidate.ExistingTestMemberId;
        var test = await database.Members.AsNoTracking().SingleAsync(x => x.Id == id, cancellationToken);
        var smells = await database.TestSmells.AsNoTracking()
            .Where(x => x.MemberId == id && chosen.Contains(x.SmellId))
            .Select(x => x.SmellId)
            .Distinct()
            .OrderBy(x => x)
            .ToListAsync(cancellationToken);
        if (smells.Count == 0)
            throw new InvalidOperationException(
                $"The test '{test.Name}' has none of the smells that ExperimentConfig.CandidateSmells names.");

        var problem = string.Join('\n', smells.Select(x => $"- The test smell '{x}': {TestSmellKinds.OfATest[x]}"));
        return new TestChange(test.Id, smells, new TestToChange(test.Name, test.FullString, problem));
    }

    public TaskVerdict Judge(AttemptEvidence attempt)
    {
        return TestChangeRules.Outcome(attempt);
    }

    public string? RejectionReason(AttemptEvidence attempt, TestAcceptanceConfig config)
    {
        throw new NotSupportedException($"The task '{Name}' is only for experiments.");
    }

    private static List<string> Chosen(ExperimentConfig config)
    {
        return config.CandidateSmells.Select(x => x.Trim().ToLowerInvariant()).Distinct().ToList();
    }
}
