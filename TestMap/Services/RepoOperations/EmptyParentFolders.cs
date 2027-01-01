namespace TestMap.Services.RepoOperations;

/// <summary>Takes away the folders that a deleted path leaves empty, below a folder that stays.</summary>
public static class EmptyParentFolders
{
    public static void Delete(string path, string root)
    {
        var fullRoot = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var rootPrefix = fullRoot + Path.DirectorySeparatorChar;
        var parent = Directory.GetParent(Path.GetFullPath(path))?.FullName;
        while (parent is not null &&
               !string.Equals(parent, fullRoot, comparison) &&
               parent.StartsWith(rootPrefix, comparison))
        {
            if (!Directory.Exists(parent) || Directory.EnumerateFileSystemEntries(parent).Any()) break;
            Directory.Delete(parent);
            parent = Directory.GetParent(parent)?.FullName;
        }
    }
}
