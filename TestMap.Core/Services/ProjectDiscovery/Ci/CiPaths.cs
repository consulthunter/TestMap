using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace TestMap.Services.ProjectDiscovery.Ci;

/// <summary>
/// Paths from workflow files. They come from other people's repositories, so a path that leaves the repository,
/// also through a link, is refused.
/// </summary>
internal static partial class CiPaths
{
    /// <summary>What <c>github.workspace</c> stands for: the top of the repository.</summary>
    public const string Workspace = "/github/workspace";

    /// <summary>A longer path is no real one, and Windows fails on it.</summary>
    private const int LongestPath = 1000;

    private const long LargestFile = 5 * 1024 * 1024;

    /// <returns>The path from the top of the repository, empty for the top itself, or null when it is refused.</returns>
    public static string? Resolve(string folder, string path)
    {
        path = path.Replace('\\', '/').Trim();
        if (path.Length > LongestPath) return null;
        if (path.IndexOfAny([CiText.Unknown, '*', '?', '[', '~', ':', '$', '%', '\0']) >= 0) return null;

        if (path == Workspace || path.StartsWith(Workspace + "/", StringComparison.Ordinal))
        {
            path = path[Workspace.Length..].TrimStart('/');
            folder = string.Empty;
        }

        if (path.StartsWith('/')) return null;

        var parts = folder.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part != "..")
            {
                parts.Add(part);
                continue;
            }

            if (parts.Count == 0) return null;
            parts.RemoveAt(parts.Count - 1);
        }

        return string.Join('/', parts);
    }

    /// <summary>The text of a file in the repository, or null when it isn't there, is a link or is too large.</summary>
    public static string? ReadFile(string repository, string path)
    {
        try
        {
            var file = new FileInfo(Path.Combine(repository, path));
            return file.Exists && file.Length <= LargestFile && !GoesThroughLink(repository, path)
                ? File.ReadAllText(file.FullName)
                : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static bool GoesThroughLink(string repository, string path)
    {
        var current = repository;
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (new FileInfo(current).LinkTarget != null || new DirectoryInfo(current).LinkTarget != null) return true;
        }

        return false;
    }

    /// <summary>The projects that <c>dotnet test</c> runs when it starts in a folder with this target.</summary>
    /// <param name="target">A solution, a project, a folder, or empty for the folder it starts in.</param>
    /// <returns>The projects, and the solution or the project that names them.</returns>
    public static (IReadOnlyList<string> Projects, string Target, string Problem) ProjectsOf(
        string repository,
        string folder,
        string target)
    {
        if (Resolve(folder, target) is not { } path)
            return ([], string.Empty, "it names a path that TestMap can't read or that leaves the repository");
        if (GoesThroughLink(repository, path)) return ([], string.Empty, $"`{path}` is a link");

        var full = Path.Combine(repository, path);
        if (Directory.Exists(full))
        {
            var names = Directory.GetFiles(full).Select(x => Path.GetFileName(x)).ToList();
            var solutions = names.Where(IsSolution).ToList();
            var projects = names.Where(IsProject).ToList();
            var place = path.Length == 0 ? "the top of the repository" : $"`{path}`";
            var chosen = (solutions.Count, projects.Count) switch
            {
                (1, 0) => solutions[0],
                (0, 1) => projects[0],
                (1, 1) when Path.GetFileNameWithoutExtension(solutions[0])
                    .Equals(Path.GetFileNameWithoutExtension(projects[0]), StringComparison.OrdinalIgnoreCase) => solutions[0],
                _ => null
            };
            if (chosen == null)
                return ([], string.Empty, solutions.Count + projects.Count == 0
                    ? $"{place} has no solution or project"
                    : $"{place} has more than one solution or project");
            path = path.Length == 0 ? chosen : $"{path}/{chosen}";
        }
        else if (!File.Exists(full))
        {
            return ([], string.Empty, $"`{path}` isn't in the repository");
        }

        if (IsProject(path)) return ([path], path, string.Empty);
        if (!IsSolution(path)) return ([], string.Empty, $"`{path}` is no solution or project");
        return SolutionProjects(repository, path) is { } listed
            ? (listed, path, string.Empty)
            : ([], string.Empty, $"`{path}` can't be read");
    }

    private static List<string>? SolutionProjects(string repository, string solution)
    {
        if (ReadFile(repository, solution) is not { } text) return null;

        IEnumerable<string> paths;
        if (solution.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
            try
            {
                using var reader = XmlReader.Create(
                    new StringReader(text),
                    new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                paths = XDocument.Load(reader).Descendants()
                    .Where(x => x.Name.LocalName == "Project")
                    .Select(x => x.Attribute("Path")?.Value ?? string.Empty);
            }
            catch (XmlException)
            {
                return null;
            }
        else
            paths = SolutionLine().Matches(text).Select(x => x.Groups[1].Value);

        var folder = solution.Contains('/') ? solution[..solution.LastIndexOf('/')] : string.Empty;
        return paths.Where(IsProject).Select(x => Resolve(folder, x)).OfType<string>().ToList();
    }

    private static bool IsSolution(string path)
    {
        return path.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) ||
               path.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsProject(string path)
    {
        return path.EndsWith("proj", StringComparison.OrdinalIgnoreCase) && Path.GetExtension(path).Length > 5;
    }

    [GeneratedRegex("""^\s*Project\("[^"\n]*"\)\s*=\s*"[^"\n]*"\s*,\s*"([^"\n]*)"\s*,""", RegexOptions.Multiline)]
    private static partial Regex SolutionLine();
}
