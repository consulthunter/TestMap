using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace TestMap.UnitTests.Persistence;

/// <summary>Keeps the text of every query and every write that a context sends to its database.</summary>
internal sealed class CommandRecorder : DbCommandInterceptor
{
    public List<string> Commands { get; } = [];

    public int CountReads(string table)
    {
        return Commands.Count(x =>
            x.TrimStart().StartsWith("SELECT", StringComparison.Ordinal) &&
            x.Contains($"FROM \"{table}\"", StringComparison.Ordinal));
    }

    public int CountWrites(string table)
    {
        return Commands.Count(x =>
            x.Contains($"INSERT INTO \"{table}\"", StringComparison.Ordinal) ||
            x.Contains($"UPDATE \"{table}\"", StringComparison.Ordinal) ||
            x.Contains($"DELETE FROM \"{table}\"", StringComparison.Ordinal));
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Commands.Add(command.CommandText);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        Commands.Add(command.CommandText);
        return ValueTask.FromResult(result);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Commands.Add(command.CommandText);
        return ValueTask.FromResult(result);
    }
}
