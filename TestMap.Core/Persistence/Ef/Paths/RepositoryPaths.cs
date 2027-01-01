namespace TestMap.Persistence.Ef.Paths;

/// <summary>
/// Paths in the database start at the top of the repository, with <c>/</c> between folders, so that it means the same on
/// another machine. The code works with full paths, and the two are changed into each other when a row is written or read.
/// </summary>
/// <param name="root">The folder of the checkout. Without it, paths are saved as they come.</param>
public sealed class RepositoryPaths(string? root)
{
    /// <summary>Where containers have the repository. Stryker and the coverage collectors write such paths.</summary>
    private static readonly string[] ContainerRoots = ["/app/project", "C:/app/project"];

    private static readonly StringComparison Comparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly string _root = string.IsNullOrWhiteSpace(root)
        ? string.Empty
        : Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

    public string Root => _root;

    /// <returns>The path from the top of the repository, or the path itself when it leads somewhere else.</returns>
    public string ToSaved(string path)
    {
        if (_root.Length == 0 || string.IsNullOrWhiteSpace(path)) return path;

        var text = path.Replace('\\', '/');
        foreach (var container in ContainerRoots)
            if (Below(container, text, StringComparison.OrdinalIgnoreCase) is { } inContainer)
                return inContainer;
        if (!Path.IsPathFullyQualified(path)) return path.Contains(':') ? path : text;

        return Below(_root.Replace('\\', '/'), Path.GetFullPath(path).Replace('\\', '/'), Comparison) ?? path;
    }

    /// <returns>The full path in this checkout.</returns>
    public string ToFull(string saved)
    {
        return _root.Length == 0 || string.IsNullOrWhiteSpace(saved) || Path.IsPathFullyQualified(saved) ||
               saved.StartsWith('/')
            ? saved
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(_root, saved)));
    }

    private static string? Below(string folder, string path, StringComparison comparison)
    {
        if (!path.StartsWith(folder, comparison)) return null;
        var rest = path[folder.Length..].TrimEnd('/');
        return rest.Length == 0 ? "." : rest[0] == '/' ? rest[1..] : null;
    }
}
