using Microsoft.CodeAnalysis;

namespace TestMap.Services.StaticAnalysis;

public interface IStaticAnalysisWorkspace
{
    IReadOnlyList<string> WorkspaceFailures { get; }

    /// <summary>
    /// The global.json files whose SDK version was left out of account so that their projects could load.
    /// </summary>
    IReadOnlyList<IgnoredSdkPin> IgnoredSdkPins => [];

    /// <summary>
    /// The solutions and projects whose packages couldn't be fetched, because the network or a feed didn't answer. Their code
    /// is read without the types of those packages, and another time it can be read completely.
    /// </summary>
    IReadOnlyCollection<string> UnreachablePackages => [];

    void ClearWorkspaceFailures();

    /// <summary>
    /// Says for which target framework each project is read, by the path of its file. From then on a project is in a
    /// solution once, and no longer once for each framework that it lists.
    ///
    /// The exception is a library that another project uses in another framework. It stays, so that the code of that one
    /// compiles, but without a path: it is only there to follow calls through it.
    /// </summary>
    void ReadFor(IReadOnlyDictionary<string, string> frameworks)
    {
    }

    Task<Solution> OpenSolutionAsync(string solutionPath, CancellationToken cancellationToken = default);
    Task<Project> OpenProjectAsync(string projectPath, CancellationToken cancellationToken = default);
    Task<Project> RefreshProjectAsync(string projectPath, CancellationToken cancellationToken = default);
}
