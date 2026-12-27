using Microsoft.EntityFrameworkCore;

namespace TestMap.Persistence.Ef;

public sealed class TestMapDatabaseInitializer
{
    /// <summary>
    /// The first migration that only version 4 has. It drops tables and columns, so a database without it
    /// holds version 3 evidence that migrating would delete.
    /// </summary>
    public const string FirstVersion4Migration = "RemoveRiskAndFlakyScoring";

    /// <summary>
    /// Applies any pending EF Core migrations to the database.
    /// On a blank database this creates the full schema via the InitialCreate migration.
    /// Calling this multiple times is safe — MigrateAsync is idempotent.
    /// A version 3 database is refused before anything in it changes.
    /// </summary>
    public async Task InitializeAsync(TestMapDbContext db, CancellationToken cancellationToken = default)
    {
        var applied = (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).ToList();
        if (applied.Count > 0 &&
            !applied.Any(id => id.EndsWith("_" + FirstVersion4Migration, StringComparison.Ordinal)))
            throw new InvalidOperationException(
                $"The database '{db.Database.GetDbConnection().DataSource}' was made by TestMap 3. TestMap 4 " +
                "doesn't convert it, and nothing in it was changed. Open it with TestMap 3, or choose another " +
                "output folder and collect the repository again.");

        await db.Database.MigrateAsync(cancellationToken);
    }
}
