using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using TestMap.Persistence.Ef;

namespace TestMap.UnitTests.Persistence;

public sealed class DatabasePageTests
{
    /// <summary>
    /// Docs/reference/database.md lists every table with who reads it, so a new table needs an answer to that.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Page_ListsTheTablesOfTheLayout()
    {
        using var db = new TestMapDbContext(
            new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite("Data Source=:memory:").Options);
        var page = File.ReadAllText(Path.Combine(RepositoryRoot.Path, "Docs", "reference", "database.md"));

        var listed = Regex.Matches(page, @"^\| `(\w+)` \| .+ \| .+ \|\r?$", RegexOptions.Multiline)
            .Select(x => x.Groups[1].Value);

        Assert.Equal(
            db.Model.GetEntityTypes().Select(x => x.GetTableName()!).Distinct().Order(StringComparer.Ordinal),
            listed.Order(StringComparer.Ordinal));
    }
}
