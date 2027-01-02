using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TestMap.Experiments.Export;
using TestMap.Experiments.Reporting;
using TestMap.Models.Configuration.Runtime;
using TestMap.Persistence.Ef;
using TestMap.Services.TestExecution.Images;

namespace TestMap.Experiments.RedundantTests;

/// <param name="Judged">The tests of the repositories that something could be said about.</param>
/// <param name="Redundant">Those that are possibly redundant.</param>
/// <param name="CanGo">Those of them that can go together.</param>
/// <param name="Generated">The generated tests that could be judged.</param>
/// <param name="Repeating">Those of them that repeat what the repository's tests do.</param>
/// <param name="WithoutFlakyTests">The repositories for which nobody knows which tests are flaky.</param>
public sealed record RedundantTestSummary(
    int Repositories, int Tests, int Judged, int Redundant, int CanGo, int Generated, int Repeating,
    IReadOnlyList<string> WithoutFlakyTests);

/// <summary>Writes what <see cref="RedundantTestSearch"/> finds in each repository of a study. Nothing is changed in the study.</summary>
public static class RedundantTestReport
{
    public const string Header =
        "repository,attempt_id,member_id,test,file,verdict,reason,can_go,replaced_by,replaced_by_ids," +
        "mutants_killed,mutants_run,only_it_kills,only_it_runs";

    private static readonly UTF8Encoding Utf8 = new(false);

    /// <param name="target">The file to write. It must not exist yet.</param>
    public static async Task<RedundantTestSummary> WriteAsync(
        FilePathConfig paths, string target, CancellationToken cancellationToken = default)
    {
        var path = Path.GetFullPath(target);
        if (Path.Exists(path)) throw new InvalidOperationException($"'{path}' exists already. Choose a file that doesn't.");

        var databases = await StudyDatabase.FindAllAsync(paths.OutputDirPath, cancellationToken);
        var found = new List<(StudyDatabase Database, FoundRedundancy Test)>();
        var withoutFlaky = new List<string>();
        foreach (var database in databases)
        {
            var flaky = await KnownFlakyTests.LoadAsync(paths, $"{database.Owner}/{database.Name}", database.Commit);
            if (!flaky.WasLookedFor) withoutFlaky.Add(database.Repository);
            await using var context = new TestMapDbContext(new DbContextOptionsBuilder<TestMapDbContext>()
                .UseSqlite(TestMapDatabaseInitializer.ReadOnlyConnection(database.Path), contextOwnsConnection: true).Options);
            var search = new RedundantTestSearch(context, flaky);
            found.AddRange((await search.FindInRepositoryAsync(cancellationToken)).Select(x => (database, x)));
            found.AddRange((await search.FindInAttemptsAsync(cancellationToken)).Select(x => (database, x)));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var lines = found
            .OrderBy(x => x.Database.Repository, StringComparer.Ordinal)
            .ThenBy(x => x.Test.AttemptId ?? 0)
            .ThenBy(x => x.Test.Result.Test.Name, StringComparer.Ordinal)
            .ThenBy(x => x.Test.Result.Test.Id)
            .Select(x => ToLine(x.Database, x.Test));
        await File.WriteAllTextAsync(path, string.Concat(lines.Prepend(Header).Select(x => x + "\n")), Utf8, cancellationToken);

        var ofRepositories = found.Where(x => x.Test.AttemptId == null).Select(x => x.Test.Result).ToList();
        var generated = found.Where(x => x.Test.AttemptId != null).Select(x => x.Test.Result).ToList();
        return new RedundantTestSummary(
            databases.Count,
            ofRepositories.Count,
            ofRepositories.Count(x => x.Verdict != RedundancyVerdict.NotJudged),
            ofRepositories.Count(x => x.Verdict == RedundancyVerdict.PossiblyRedundant),
            ofRepositories.Count(x => x.CanGo),
            generated.Count(x => x.Verdict != RedundancyVerdict.NotJudged),
            generated.Count(x => x.Verdict == RedundancyVerdict.PossiblyRedundant),
            withoutFlaky);
    }

    private static string ToLine(StudyDatabase database, FoundRedundancy found)
    {
        var result = found.Result;
        string[] fields =
        [
            database.Repository,
            found.AttemptId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            Text(result.Test.Id),
            result.Test.Name,
            found.FilePath,
            result.Verdict switch
            {
                RedundancyVerdict.Needed => "needed",
                RedundancyVerdict.PossiblyRedundant => "possibly-redundant",
                _ => "not-judged"
            },
            result.Reason,
            // A generated test isn't in the repository, so it is in no set of it.
            found.AttemptId != null ? string.Empty : result.CanGo ? "true" : "false",
            string.Join("; ", result.ReplacedBy.Select(x => x.Name)),
            string.Join("; ", result.ReplacedBy.Select(x => Text(x.Id))),
            Text(result.Killed),
            Text(result.Reached),
            Text(result.OnlyItKills),
            Text(result.OnlyItReaches)
        ];
        return string.Join(',', fields.Select(CsvRecords.Escape));
    }

    private static string Text(int number) => number.ToString(CultureInfo.InvariantCulture);
}
