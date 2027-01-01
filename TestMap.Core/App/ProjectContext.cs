using Serilog;
using TestMap.Models;
using TestMap.Models.Generation;
using TestMap.Models.Targets;

namespace TestMap.App;

public class ProjectContext
{
    public ProjectModel Project { get; init; }
    public ILogger Logger => Project.Logger!;

    // Optional runtime-only state
    public string? RepoPath { get; set; }
    public string? CurrentCommit { get; set; }
    public RepositoryTarget? RepositoryTarget => Project.RepositoryTarget;
    public MaterializedRevision? MaterializedRevision
    {
        get => Project.MaterializedRevision;
        set => Project.MaterializedRevision = value;
    }
    public string? VerifiedBaseCommit => MaterializedRevision is { Status: MaterializationStatus.Available } revision
        ? revision.ResolvedCommit
        : null;
    public TestBootstrapRuntimeState? TestBootstrapState { get; set; }

    /// <summary>Whether this run has its checkout for itself until it ends, so that no step has to take it again.</summary>
    public bool HoldsCheckout { get; set; }

    /// <summary>Whether the database already holds the analysis of the repository's code, so that no step does it again.</summary>
    public bool IsAnalyzed { get; set; }

    /// <summary>What the analysis of the repository's code left out for a reason that can be gone the next time.</summary>
    public List<string> AnalysisProblems { get; } = [];

    public ProjectContext(
        ProjectModel project
    )
    {
        Project = project;
    }
}
