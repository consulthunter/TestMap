using Microsoft.EntityFrameworkCore;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Services.Tasks;
using TestMap.Services.TestGeneration.Patches;

namespace TestMap.UnitTests.Tasks;

/// <summary>
/// A made-up second task, as different from the first one as it can be: it works on a test instead of a method, only
/// experiments can do it, it uses none of the settings for choosing methods, and only the mutation score decides.
/// </summary>
internal sealed class StrengthenTestTask : ITaskDefinition
{
    public string Name => "strengthen-test";
    public int Version => 3;
    public TaskDescription Description { get; } = new("Strengthen a test.", "A test.", "That test.", "It finds more.");
    public SubjectKind WorksOn => SubjectKind.Test;
    public bool OnlyInExperiments => true;
    public IReadOnlySet<CandidateSetting> CandidateSettings { get; } = new HashSet<CandidateSetting>();

    public TaskChanges MayChange { get; } = new(
        TestActionExecutorMode.BasicExtension,
        new HashSet<TestGenerationApproach> { TestGenerationApproach.Naive },
        "make the target test find more mistakes.", "Change nothing but that test.", ["Change the target test only."]);

    public string NotFoundReason => "it calls no method.";

    public async Task<IReadOnlyList<CandidateMethod>> FindCandidatesAsync(
        CandidateSearch search, CancellationToken cancellationToken = default)
    {
        return await (
                from call in search.Database.Invocations.AsNoTracking()
                join test in search.Database.Members on call.MemberId equals test.Id
                join method in search.Database.Members on call.InvokedMemberId equals method.Id
                where test.IsTestMember && !method.IsTestMember
                orderby test.Id
                select new CandidateMethod
                {
                    SubjectKind = SubjectKind.Test, MemberId = method.Id, MethodName = method.Name,
                    Signature = method.Signature, SourceCode = method.FullString,
                    ExistingTestMemberId = test.Id, ExistingTestMethodName = test.Name
                })
            .ToListAsync(cancellationToken);
    }

    public string IneligibilityReason(CandidateFacts candidate)
    {
        return candidate.ExistingTestOutcome == "Passed" ? "" : "The test doesn't pass.";
    }

    public TaskVerdict Judge(AttemptEvidence attempt)
    {
        return attempt is { AllTestsPassed: true, MutationScoreImproved: true }
            ? new TaskVerdict(GeneratedTestClassification.ValidatedEvidencePositive, "The test finds more mistakes.")
            : new TaskVerdict(GeneratedTestClassification.ValidatedLowImpact, "The test finds as much as before.");
    }

    public string? RejectionReason(AttemptEvidence attempt, TestAcceptanceConfig config)
    {
        throw new NotSupportedException("generate-tests can't do this task.");
    }
}
