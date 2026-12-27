using Microsoft.CodeAnalysis;

namespace TestMap.Services.StaticAnalysis;

public interface IStaticAnalysisWorkspace
{
    IReadOnlyList<string> WorkspaceFailures { get; }

    /// <summary>
    /// The global.json files whose SDK version was left out of account so that their projects could load.
    /// </summary>
    IReadOnlyList<IgnoredSdkPin> IgnoredSdkPins => [];

    void ClearWorkspaceFailures();

    Task<Solution> OpenSolutionAsync(string solutionPath, CancellationToken cancellationToken = default);
    Task<Project> OpenProjectAsync(string projectPath, CancellationToken cancellationToken = default);
    Task<Project> RefreshProjectAsync(string projectPath, CancellationToken cancellationToken = default);
}
