using System.Xml;
using System.Xml.Linq;

namespace TestMap.Rules;

/// <summary>
/// Packages that a project gets from a file above it. Only their text is read, not what MSBuild makes of it: a condition
/// isn't looked at, and every file up to the top counts, although MSBuild takes only the nearest by itself.
/// </summary>
internal static class SharedPackages
{
    private static readonly string[] Names =
        ["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"];

    /// <returns>The file, from the top of the repository, or null.</returns>
    public static string? FindFileWith(string package, string repositoryDirectory, string projectFile)
    {
        var top = Path.GetFullPath(repositoryDirectory);
        for (var folder = Path.GetDirectoryName(Path.GetFullPath(projectFile)); folder != null; folder = Path.GetDirectoryName(folder))
        {
            foreach (var name in Names)
            {
                var path = Path.Combine(folder, name);
                if (File.Exists(path) && Adds(path, package))
                    return Path.GetRelativePath(top, path).Replace('\\', '/');
            }

            if (Path.TrimEndingDirectorySeparator(folder).Equals(Path.TrimEndingDirectorySeparator(top), StringComparison.OrdinalIgnoreCase))
                return null;
        }

        return null;
    }

    /// <summary>A <c>PackageVersion</c> only names a version, and an <c>Update</c> only changes what is there already.</summary>
    private static bool Adds(string path, string package)
    {
        try
        {
            return XDocument.Load(path).Descendants()
                .Where(x => x.Name.LocalName is "PackageReference" or "GlobalPackageReference")
                .Any(x => package.Equals(x.Attribute("Include")?.Value.Trim(), StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
