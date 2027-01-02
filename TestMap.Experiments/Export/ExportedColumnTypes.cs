using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using TestMap.Persistence.Ef;

namespace TestMap.Experiments.Export;

/// <param name="Name"><c>integer</c>, <c>real</c>, <c>text</c> or <c>boolean</c>, which is 0 or 1.</param>
/// <param name="CanBeUnknown">Whether an empty cell means that the value isn't known. In another text column it is a text without
/// characters.</param>
public sealed record ExportedColumnType(string Name, bool CanBeUnknown);

/// <summary>The types of the database's columns, from the layout of this build.</summary>
public static class ExportedColumnTypes
{
    /// <summary>The columns of each table of the layout.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, ExportedColumnType>> ByTable = Read();

    public static ExportedColumnType Of(ExportedTable table, ExportedColumn column) => ByTable[table.Name][column.Name];

    private static Dictionary<string, IReadOnlyDictionary<string, ExportedColumnType>> Read()
    {
        using var db = new TestMapDbContext(
            new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite("Data Source=:memory:").Options);
        return db.Model.GetRelationalModel().Tables.ToDictionary(
            table => table.Name,
            IReadOnlyDictionary<string, ExportedColumnType> (table) => table.Columns.ToDictionary(x => x.Name, TypeOf));
    }

    private static ExportedColumnType TypeOf(IColumn column)
    {
        var type = column.PropertyMappings.First().Property.ClrType;
        var isBoolean = (Nullable.GetUnderlyingType(type) ?? type) == typeof(bool);
        return new ExportedColumnType(
            isBoolean ? "boolean" : column.StoreType.ToLowerInvariant(),
            column.IsNullable);
    }
}
