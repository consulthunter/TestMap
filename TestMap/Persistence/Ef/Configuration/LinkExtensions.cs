using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace TestMap.Persistence.Ef.Configuration;

/// <summary>
/// The links between tables that no property of an entity follows. SQLite checks each of them, and EF gives each an index.
/// </summary>
internal static class LinkExtensions
{
    /// <summary>The row describes the other one, and goes with it.</summary>
    public static void BelongsTo<TParent>(
        this EntityTypeBuilder builder, params string[] columns) where TParent : class
    {
        foreach (var column in columns) Link(builder, typeof(TParent), column, DeleteBehavior.Cascade);
    }

    /// <summary>The row stays without the other one, and then says that it doesn't know it.</summary>
    public static void MayKnow<TOther>(
        this EntityTypeBuilder builder, params string[] columns) where TOther : class
    {
        foreach (var column in columns) Link(builder, typeof(TOther), column, DeleteBehavior.SetNull);
    }

    /// <summary>The row is a result that needs the other one, so the other one can't be deleted before it.</summary>
    public static void Needs<TOther>(
        this EntityTypeBuilder builder, params string[] columns) where TOther : class
    {
        foreach (var column in columns) Link(builder, typeof(TOther), column, DeleteBehavior.Restrict);
    }

    private static void Link(EntityTypeBuilder builder, Type other, string column, DeleteBehavior onDelete)
    {
        builder.HasOne(other, null).WithMany().HasForeignKey(column).OnDelete(onDelete);
    }
}
