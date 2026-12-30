namespace TestMap.Services.StaticAnalysis;

/// <summary>Knows what each restore left on disk, and so when it has to run again.</summary>
internal sealed class RestoredPackages
{
    private const string AssetsFile = "project.assets.json";

    private static readonly EnumerationOptions Below = new()
    {
        RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint
    };

    private readonly Dictionary<string, IReadOnlyList<string>> _filesOf = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DateTime Written, long Length)> _stamps = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="path">A solution or project.</param>
    /// <returns>
    /// Whether it was never restored, or a file of its restore is gone or was written by another build, such as one in
    /// a container, where the packages are in another folder. A restore that left nothing isn't tried again.
    /// </returns>
    public bool IsNeeded(string path)
    {
        return !_filesOf.TryGetValue(path, out var files) || files.Any(x => StampOf(x) != _stamps[x]);
    }

    /// <returns>A solution whose restore did this project too, or null when there is none.</returns>
    public string? SolutionOf(string projectPath)
    {
        var assets = AssetsOf(projectPath);
        return _filesOf.FirstOrDefault(x =>
            !IsProject(x.Key) && x.Key != projectPath && x.Value.Contains(assets, StringComparer.OrdinalIgnoreCase)).Key;
    }

    public void Record(string path)
    {
        var files = IsProject(path)
            ? File.Exists(AssetsOf(path)) ? [AssetsOf(path)] : []
            : Directory.EnumerateFiles(Path.GetDirectoryName(path)!, AssetsFile, Below).ToList();
        _filesOf[path] = files;
        foreach (var file in files) _stamps[file] = StampOf(file)!.Value;
    }

    private static bool IsProject(string path)
    {
        return Path.GetExtension(path).EndsWith("proj", StringComparison.OrdinalIgnoreCase);
    }

    private static string AssetsOf(string projectPath)
    {
        return Path.Combine(Path.GetDirectoryName(projectPath)!, "obj", AssetsFile);
    }

    private static (DateTime Written, long Length)? StampOf(string file)
    {
        var info = new FileInfo(file);
        return info.Exists ? (info.LastWriteTimeUtc, info.Length) : null;
    }
}
