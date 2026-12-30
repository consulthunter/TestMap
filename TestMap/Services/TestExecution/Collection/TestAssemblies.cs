using Microsoft.EntityFrameworkCore;
using TestMap.Persistence.Ef;

namespace TestMap.Services.TestExecution.Collection;

/// <summary>Finds the project of a test assembly. The result files have the path of the assembly, and nothing of the project.</summary>
internal sealed class TestAssemblies
{
    private readonly IReadOnlyList<(int Id, string Folder, string Name)> _projects;

    private TestAssemblies(IEnumerable<(int Id, string FilePath)> projects)
    {
        _projects = projects
            .Select(x => (x.Id, Normalize(Path.GetDirectoryName(x.FilePath) ?? string.Empty), NameWithoutEnding(x.FilePath)))
            .ToList();
    }

    public static async Task<TestAssemblies> LoadAsync(
        TestMapDbContext database, CancellationToken cancellationToken = default)
    {
        var projects = await database.CSharpProjects.AsNoTracking()
            .Select(x => new { x.Id, x.FilePath })
            .ToListAsync(cancellationToken);
        return new TestAssemblies(projects.Select(x => (x.Id, x.FilePath)));
    }

    /// <summary>
    /// An assembly has the name of its project file, unless the project says otherwise. Of several with that name, it is
    /// the one whose folder the assembly is in.
    /// </summary>
    /// <param name="path">The path of the assembly in the container, or the one of the project file.</param>
    /// <returns>The id of the project, or null when none fits or it isn't clear which one.</returns>
    public int? Find(string path)
    {
        var name = NameWithoutEnding(path);
        var candidates = _projects.Where(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (candidates.Count > 1)
        {
            var folder = Normalize(path);
            var bin = folder.LastIndexOf("/bin/", StringComparison.OrdinalIgnoreCase);
            folder = bin < 0 ? Normalize(Path.GetDirectoryName(path) ?? string.Empty) : folder[..bin];
            var inRepository = folder.Replace("/app/project", string.Empty, StringComparison.OrdinalIgnoreCase);
            candidates = candidates
                .Where(x => x.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase) ||
                            (inRepository.Length > 0 && x.Folder.EndsWith(inRepository, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        return candidates.Count == 1 ? candidates[0].Id : null;
    }

    /// <returns>The file name of the assembly.</returns>
    public static string NameOf(string path)
    {
        var name = NameWithoutEnding(path);
        return name.Length == 0 ? string.Empty : name + ".dll";
    }

    /// <summary>The build puts an assembly in <c>bin/&lt;configuration&gt;/&lt;framework&gt;</c>.</summary>
    public static string FrameworkOf(string path)
    {
        var parts = Normalize(path).Split('/');
        var bin = Array.FindLastIndex(parts, x => x.Equals("bin", StringComparison.OrdinalIgnoreCase));
        return bin >= 0 && bin + 3 < parts.Length ? parts[bin + 2].ToLowerInvariant() : string.Empty;
    }

    private static string NameWithoutEnding(string path)
    {
        return Path.GetFileNameWithoutExtension(Normalize(path));
    }

    private static string Normalize(string path)
    {
        return path.Replace('\\', '/').TrimEnd('/');
    }
}
