using Microsoft.EntityFrameworkCore;

namespace TestMap.Persistence.Ef.Repositories.Code;

internal static class ProjectLookup
{
    /// <returns>The project with this path, or null when there is none or no path is given.</returns>
    public static async Task<int?> FindProjectIdAsync(this TestMapDbContext database, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        var projects = await database.CSharpProjects.AsNoTracking()
            .Select(x => new { x.Id, x.FilePath })
            .ToListAsync();
        var name = Path.GetFullPath(path);
        return projects
            .Where(x => Path.GetFullPath(x.FilePath).Equals(name, StringComparison.OrdinalIgnoreCase))
            .Select(x => (int?)x.Id)
            .FirstOrDefault();
    }
}
