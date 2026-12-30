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

    /// <summary>The list of columns that stay without a reader can't name one that is gone.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Page_ListsOnlyColumnsOfTheLayoutAsUnread()
    {
        using var db = new TestMapDbContext(
            new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite("Data Source=:memory:").Options);
        var page = File.ReadAllText(Path.Combine(RepositoryRoot.Path, "Docs", "reference", "database.md"));
        var columns = db.Model.GetEntityTypes()
            .SelectMany(x => x.GetProperties().Select(y => $"{x.GetTableName()}.{y.GetColumnName()}"))
            .ToHashSet();

        var listed = Regex.Matches(page, @"^\| `(\w+)`: (.+) \| .+ \|\r?$", RegexOptions.Multiline)
            .SelectMany(row => Regex.Matches(row.Groups[2].Value, @"`(\w+)`")
                .Select(column => $"{row.Groups[1].Value}.{column.Groups[1].Value}"))
            .ToList();

        Assert.NotEmpty(listed);
        Assert.All(listed, x => Assert.Contains(x, columns));
    }
}
