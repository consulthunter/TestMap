using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using TestMap.Experiments.Export;

namespace TestMap.UnitTests.Export;

public sealed class ExportedTablesTests
{
    /// <summary>
    /// What the analysis counts on: each table with its columns and their types. When this test fails, the files change.
    /// Something that goes, or gets another name, type or meaning, needs a higher <see cref="ExportedTables.Version"/>, and the
    /// analysis has to learn that version in <c>Analysis/src/analysis/tables.py</c>. Then set the new checksum here.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Version_TheColumnsAreTheOnesOfTheVersion()
    {
        var columns = string.Join('\n', ExportedTables.All.SelectMany(table => table.Columns.Select(column =>
            $"{table.Name}.{column.Name} {ExportedColumnTypes.Of(table, column)} {column.IsFile}")));

        Assert.Equal(
            (1, "1d0036600c01af7b"),
            (ExportedTables.Version, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(columns)))[..16]));
    }

    /// <summary>A new table or column of the database is exported, or the list says why not.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void All_NothingOfTheLayoutIsForgotten()
    {
        Assert.Equal(
            ExportedColumnTypes.ByTable.Keys.Order(),
            ExportedTables.All.Select(x => x.Name).Concat(ExportedTables.LeftOut.Keys).Order());
        Assert.All(ExportedTables.All, table => Assert.Equal(
            ExportedColumnTypes.ByTable[table.Name].Keys.Order(),
            table.Columns.Select(x => x.Name).Concat(table.LeftOut?.Keys ?? []).Order()));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void All_TheFirstColumnIsTheId() => Assert.All(ExportedTables.All, x => Assert.Equal("id", x.Columns[0].Name));

    /// <summary>Docs/reference/tables.md is written from the tables. Run the tests with TESTMAP_UPDATE_DOCS=1 to write it again.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Page_IsTheOneTheTablesGive()
    {
        var path = Path.Combine(RepositoryRoot.Path, ExportedTablesPage.FilePath);
        var page = ExportedTablesPage.Write();
        if (Environment.GetEnvironmentVariable("TESTMAP_UPDATE_DOCS") == "1") File.WriteAllText(path, page);

        var saved = File.Exists(path) ? File.ReadAllText(path).Replace("\r\n", "\n") : string.Empty;
        Assert.True(saved == page,
            "Docs/reference/tables.md is out of date. Run the unit tests with TESTMAP_UPDATE_DOCS=1 to write it again.");
        Assert.All(Regex.Matches(page, @"\]\((\.?\.?/?[^)#:]+\.md)(?:#([^)]+))?\)"), link =>
        {
            var target = Path.Combine(RepositoryRoot.Path, "Docs", "reference", link.Groups[1].Value);
            Assert.True(File.Exists(target), link.Value);
            if (link.Groups[2].Success)
                Assert.Contains(link.Groups[2].Value, Regex.Matches(File.ReadAllText(target), "^#+ (.+?)\r?$", RegexOptions.Multiline)
                    .Select(x => Regex.Replace(x.Groups[1].Value.ToLowerInvariant(), "[^a-z0-9 -]", "").Replace(' ', '-')));
        });
    }
}
