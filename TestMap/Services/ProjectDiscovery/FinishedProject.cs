namespace TestMap.Services.ProjectDiscovery;

/// <summary>
/// The properties and packages of a project after all its imported files, or of the project file alone when MSBuild
/// can't read it.
/// </summary>
/// <param name="Frameworks">The target frameworks that it has on Linux, or on Windows when it has none there.</param>
/// <param name="Packages">The names of its packages, without those that other projects or packages bring.</param>
/// <param name="References">The assemblies that an older project file names itself, without version.</param>
/// <param name="ProjectReferences">The full paths of the projects it uses.</param>
/// <param name="Problem">Why MSBuild couldn't read the project. Empty when it could.</param>
internal sealed record FinishedProject(
    IReadOnlyDictionary<string, string> Properties,
    IReadOnlyList<string> Frameworks,
    IReadOnlyList<string> Packages,
    IReadOnlyList<string> References,
    IReadOnlyList<string> ProjectReferences,
    string Problem = "")
{
    public const string FromMsBuild = "msbuild";
    public const string FromProjectFile = "project file";

    public string Source => Problem.Length == 0 ? FromMsBuild : FromProjectFile;

    /// <summary>The value of a property, or an empty text when nothing sets it.</summary>
    public string GetProperty(string name)
    {
        return Properties.TryGetValue(name, out var value) ? value : string.Empty;
    }
}
