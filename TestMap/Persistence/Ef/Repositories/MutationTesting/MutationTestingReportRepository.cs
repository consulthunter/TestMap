using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TestMap.Models.Code;
using TestMap.Models.MutationTesting;
using TestMap.Models.Results;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Entities.MutationTesting;
using TestMap.Persistence.Ef.Mappings;
using TestMap.Persistence.Ef.Repositories.Code;

namespace TestMap.Persistence.Ef.Repositories.MutationTesting;

public class MutationTestingReportRepository
{
    private readonly TestMapDbContext _context;

    public MutationTestingReportRepository(TestMapDbContext context)
    {
        _context = context;
    }

    public async Task<int> InsertOrUpdateAsync(
        StrykerMutationResults model,
        int? testRunId,
        double mutationScore,
        MutationTestingReportScope? scope = null)
    {
        scope ??= MutationTestingReportScope.SolutionBaseline();
        var sourceProjectId = await _context.FindProjectIdAsync(scope.SourceProjectPath);
        var testProjectId = await _context.FindProjectIdAsync(scope.TestProjectPath);
        var existing = await _context.MutationTestingReports.FirstOrDefaultAsync(x =>
            x.TestRunId == testRunId &&
            x.ExperimentRunId == scope.ExperimentRunId &&
            x.ScopeKind == scope.ScopeKind &&
            x.ReportRole == scope.ReportRole &&
            x.SourceProjectId == sourceProjectId &&
            x.TestProjectId == testProjectId &&
            x.TargetFramework == scope.TargetFramework &&
            x.SchemaVersion == model.schemaVersion &&
            x.ProjectRoot == model.projectRoot);

        if (existing != null)
        {
            if (HasChanged(existing, model, testRunId, mutationScore, scope))
            {
                existing.MutationScore = mutationScore;
                existing.TestRunId = testRunId;
                existing.ExperimentRunId = scope.ExperimentRunId;
                existing.ScopeKind = scope.ScopeKind;
                existing.IsBaseline = scope.IsBaseline;
                existing.ReportRole = scope.ReportRole;
                existing.TargetFramework = scope.TargetFramework;
                existing.ReportPath = model.SavedReportPath;
                existing.RanAllTests = model.RanAllTests;
                await _context.SaveChangesAsync();
            }

            await PersistMutantsAsync(existing.Id, model, scope.Attempt ?? MemberAnalysisOrigin.Baseline());
            return existing.Id;
        }

        var entity = model.ToEntity(testRunId, mutationScore, scope, sourceProjectId, testProjectId);
        _context.MutationTestingReports.Add(entity);
        await _context.SaveChangesAsync();
        await PersistMutantsAsync(entity.Id, model, scope.Attempt ?? MemberAnalysisOrigin.Baseline());
        return entity.Id;
    }

    private static bool HasChanged(
        MutationTestingReportEntity entity,
        StrykerMutationResults model,
        int? testRunId,
        double mutationScore,
        MutationTestingReportScope scope)
    {
        return entity.MutationScore != mutationScore ||
               entity.TestRunId != testRunId ||
               entity.ExperimentRunId != scope.ExperimentRunId ||
               entity.ScopeKind != scope.ScopeKind ||
               entity.IsBaseline != scope.IsBaseline ||
               entity.ReportRole != scope.ReportRole ||
               entity.TargetFramework != scope.TargetFramework ||
               entity.ReportPath != model.SavedReportPath ||
               entity.RanAllTests != model.RanAllTests ||
               entity.SchemaVersion != model.schemaVersion ||
               entity.ProjectRoot != model.projectRoot;
    }

    /// <summary>
    /// Saves what the report says about each mutant. A mutant that is known keeps its row, and only a new one gets one.
    /// </summary>
    private async Task PersistMutantsAsync(int reportId, StrykerMutationResults model, MemberAnalysisOrigin origin)
    {
        var projectRoot = model.projectRoot ?? string.Empty;
        var membersByFile = await ReadMembersAsync(origin);
        var testById = FindTests(model, projectRoot, membersByFile);
        var known = await _context.Mutants.AsNoTracking().SeenBy(origin)
            .ToDictionaryAsync(x => x.ContentHash, x => x.Id);

        var isOwnTransaction = _context.Database.CurrentTransaction == null;
        await using var transaction = isOwnTransaction ? await _context.Database.BeginTransactionAsync() : null;

        // The report was read before. What it says now replaces that.
        await _context.MutantResults.Where(x => x.MutationTestingReportId == reportId).ExecuteDeleteAsync();

        var added = new Dictionary<string, MutantEntity>();
        var seen = new List<(string Hash, StrykerMutant Mutant)>();
        var timesSeen = new Dictionary<string, int>();
        foreach (var (reportedPath, file) in model.files ?? [])
        {
            var code = ReportedCode.Read(file.source, MembersIn(membersByFile, reportedPath, projectRoot, false));
            foreach (var mutant in file.mutants ?? [])
            {
                var row = ToMutant(mutant, file.source ?? string.Empty, code);
                if (row.MemberId == null) row.FilePath = InRepository(reportedPath, projectRoot);

                var owner = row.MemberId?.ToString() ?? _context.Paths.ToSaved(row.FilePath);
                var place = $"{owner}:{row.StartLine}:{row.StartColumn}:{row.EndLine}:{row.EndColumn}:" +
                            $"{row.MutatorName}:{row.Replacement}";
                // No report had one yet, but the same change made twice would have two results.
                var times = timesSeen[place] = timesSeen.GetValueOrDefault(place) + 1;
                if (times > 1) place += $":{times}";

                row.ContentHash = Utilities.Utilities.ComputeSha256(place);
                if (row.MemberId == null && !origin.IsBaseline && !known.ContainsKey(row.ContentHash))
                {
                    // Without a method, nothing else says whose code it is.
                    row.OriginKind = origin.Kind;
                    row.OriginAttemptId = origin.AttemptId;
                    row.ContentHash = Utilities.Utilities.ComputeSha256($"{place}:{origin.Kind}:{origin.AttemptId}");
                }

                if (!known.ContainsKey(row.ContentHash)) added.Add(row.ContentHash, row);
                seen.Add((row.ContentHash, mutant));
            }
        }

        _context.Mutants.AddRange(added.Values);
        await _context.SaveChangesAsync();
        foreach (var (hash, row) in added) known[hash] = row.Id;

        var results = seen.Select(x => ToResult(reportId, known[x.Hash], x.Mutant, testById)).ToList();
        _context.MutantResults.AddRange(results);
        await _context.SaveChangesAsync();
        await InsertTestsAsync(results.Zip(seen, (result, x) => (result.Id, x.Mutant)), testById);
        if (transaction != null) await transaction.CommitAsync();

        // Every attempt adds thousands, and nobody changes them.
        foreach (var row in added.Values) _context.Entry(row).State = EntityState.Detached;
        foreach (var row in results) _context.Entry(row).State = EntityState.Detached;
    }

    /// <summary>
    /// The methods of the code that the report describes, by file. For one that an attempt changed, that is only the
    /// attempt's row.
    /// </summary>
    private async Task<List<IGrouping<string, MemberEntity>>> ReadMembersAsync(MemberAnalysisOrigin origin)
    {
        var rows = await _context.Members.AsNoTracking().SeenBy(origin)
            .Join(_context.Objects, member => member.ObjectEntityId, type => type.Id,
                (member, type) => new { Member = member, type.FileId })
            .Join(_context.Files, x => x.FileId, file => file.Id, (x, file) => new { x.Member, file.FilePath })
            .ToListAsync();
        var changed = rows
            .Where(x => x.Member.OriginKind != MemberOrigin.Baseline)
            .Select(x => (x.Member.ObjectEntityId, x.Member.Signature))
            .ToHashSet();
        return rows
            .Where(x => x.Member.OriginKind != MemberOrigin.Baseline ||
                        !changed.Contains((x.Member.ObjectEntityId, x.Member.Signature)))
            .GroupBy(x => x.FilePath, x => x.Member)
            .ToList();
    }

    private static IEnumerable<MemberEntity> MembersIn(
        IEnumerable<IGrouping<string, MemberEntity>> membersByFile, string reportedPath, string projectRoot, bool tests)
    {
        // Program.cs of one project also ends like that of another. The right one has the most folders in common.
        return membersByFile
            .Where(x => PathsMatch(x.Key, reportedPath, projectRoot))
            .GroupBy(x => SameEnd(x.Key, InRepository(reportedPath, projectRoot)))
            .OrderByDescending(x => x.Key)
            .Take(1)
            .SelectMany(x => x)
            .SelectMany(x => x)
            .Where(x => x.IsTestMember == tests);
    }

    /// <summary>How many parts of the two paths are the same, from the end.</summary>
    private static int SameEnd(string one, string other)
    {
        return NormalizeForComparison(one).Split('/').Reverse()
            .Zip(NormalizeForComparison(other).Split('/').Reverse())
            .TakeWhile(x => x.First == x.Second)
            .Count();
    }

    /// <summary>The method of each of the report's test ids. A test with several cases has an id for each.</summary>
    private static Dictionary<string, int> FindTests(
        StrykerMutationResults model, string projectRoot, List<IGrouping<string, MemberEntity>> membersByFile)
    {
        var testById = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (reportedPath, file) in model.testFiles ?? [])
        {
            var code = ReportedCode.Read(file.source, MembersIn(membersByFile, reportedPath, projectRoot, true));
            foreach (var test in file.tests ?? [])
                if (test.location?.start is { } start && code.At(start.line - 1) is { } place)
                    testById[test.id] = place.Member.Id;
        }

        return testById;
    }

    private static MutantEntity ToMutant(StrykerMutant mutant, string source, ReportedCode code)
    {
        var location = ToLocation(mutant.location);
        var place = code.At(location.StartLineNumber);
        var firstLine = place?.FirstLine ?? 0;
        return new MutantEntity
        {
            MemberId = place?.Member.Id,
            OriginKind = place?.Member.OriginKind ?? MemberOrigin.Baseline,
            OriginAttemptId = place?.Member.OriginAttemptId,
            StartLine = location.StartLineNumber - firstLine,
            StartColumn = location.BodyStartPosition,
            EndLine = location.EndLineNumber - firstLine,
            EndColumn = location.BodyEndPosition,
            MutatorName = mutant.mutatorName ?? string.Empty,
            OriginalCode = ExtractOriginalCode(source, location),
            Replacement = mutant.replacement ?? string.Empty
        };
    }

    private static MutantResultEntity ToResult(
        int reportId, int mutantId, StrykerMutant mutant, IReadOnlyDictionary<string, int> testById)
    {
        // Stryker has no list for a mutant that it didn't test.
        var isListed = mutant.coveredBy != null || mutant.killedBy is { Count: > 0 } ||
                       string.Equals(mutant.status, "NoCoverage", StringComparison.OrdinalIgnoreCase);
        return new MutantResultEntity
        {
            MutationTestingReportId = reportId,
            MutantId = mutantId,
            StrykerMutantId = mutant.id ?? string.Empty,
            Status = mutant.status ?? string.Empty,
            StatusReason = mutant.statusReason ?? string.Empty,
            IsStatic = mutant.@static,
            OtherTestsReached = isListed ? TestsOf(mutant).Count(x => !testById.ContainsKey(x)) : null,
            OtherTestsKilled = isListed ? (mutant.killedBy ?? []).Distinct().Count(x => !testById.ContainsKey(x)) : null
        };
    }

    /// <summary>A test that killed the mutant also reached it, whether Stryker lists it there or not.</summary>
    private static IEnumerable<string> TestsOf(StrykerMutant mutant)
    {
        return (mutant.coveredBy ?? []).Union(mutant.killedBy ?? []);
    }

    /// <summary>
    /// A report of a small repository already has a hundred thousand of these. EF would keep each in memory and take
    /// many times as long.
    /// </summary>
    private async Task InsertTestsAsync(
        IEnumerable<(int ResultId, StrykerMutant Mutant)> results, IReadOnlyDictionary<string, int> testById)
    {
        await using var command = _context.Database.GetDbConnection().CreateCommand();
        command.Transaction = _context.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText =
            "INSERT INTO mutant_tests (mutant_result_id, test_member_id, killed) VALUES ($result, $test, $killed)";
        var parameters = new[] { "$result", "$test", "$killed" }.Select(name =>
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            command.Parameters.Add(parameter);
            return parameter;
        }).ToList();

        foreach (var (resultId, mutant) in results)
        {
            var killedBy = (mutant.killedBy ?? []).ToHashSet(StringComparer.Ordinal);
            var tests = TestsOf(mutant)
                .Where(testById.ContainsKey)
                .GroupBy(x => testById[x])
                .OrderBy(x => x.Key);
            foreach (var test in tests)
            {
                parameters[0].Value = resultId;
                parameters[1].Value = test.Key;
                parameters[2].Value = test.Any(killedBy.Contains) ? 1 : 0;
                await command.ExecuteNonQueryAsync();
            }
        }
    }

    /// <summary>
    /// Slices the original (pre-mutation) code out of the file source using the mutant's
    /// stored location. Location coordinates are 0-based (Stryker's 1-based values are
    /// decremented by 1 on import). End column is exclusive.
    /// </summary>
    internal static string ExtractOriginalCode(string source, Location location)
    {
        if (string.IsNullOrEmpty(source)) return string.Empty;

        var lines = source.Split('\n');
        var startLine = location.StartLineNumber;
        var endLine   = location.EndLineNumber;
        var startCol  = location.BodyStartPosition;
        var endCol    = location.BodyEndPosition;

        if (startLine < 0 || startLine >= lines.Length) return string.Empty;
        endLine = Math.Min(endLine, lines.Length - 1);

        if (startLine == endLine)
        {
            var line     = lines[startLine].TrimEnd('\r');
            var safeStart = Math.Min(startCol, line.Length);
            var safeEnd   = Math.Min(endCol,   line.Length);
            return safeEnd > safeStart ? line[safeStart..safeEnd] : string.Empty;
        }

        // Multi-line mutant — join all spanned lines.
        var sb = new StringBuilder();
        for (var i = startLine; i <= endLine; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (i == startLine)
                sb.Append(line[Math.Min(startCol, line.Length)..]);
            else if (i == endLine)
                sb.Append(line[..Math.Min(endCol, line.Length)]);
            else
                sb.Append(line);

            if (i < endLine) sb.Append('\n');
        }
        return sb.ToString().Trim();
    }

    private static Location ToLocation(StrykerLocation? location)
    {
        return new Location(
            Math.Max(0, (location?.start?.line ?? 1) - 1),
            Math.Max(0, (location?.start?.column ?? 1) - 1),
            Math.Max(0, (location?.end?.line ?? 1) - 1),
            Math.Max(0, (location?.end?.column ?? 1) - 1));
    }

    /// <summary>Stryker may name a file from the folder of its project. The database has it from the top of the repository.</summary>
    private static string InRepository(string path, string projectRoot)
    {
        var isWhole = path.StartsWith('/') || Path.IsPathFullyQualified(path) || (path.Length > 1 && path[1] == ':');
        return isWhole || string.IsNullOrWhiteSpace(projectRoot) ? path : $"{projectRoot.TrimEnd('/', '\\')}/{path}";
    }

    internal static bool PathsMatch(string storedPath, string reportedPath, string projectRoot)
    {
        var stored = NormalizeForComparison(storedPath);
        var reported = NormalizeForComparison(reportedPath);
        var reportedRelative = ToProjectRelativeComparisonPath(reported, projectRoot);

        return stored == reported ||
               stored == reportedRelative ||
               stored.EndsWith("/" + reportedRelative, StringComparison.OrdinalIgnoreCase) ||
               reported.EndsWith("/" + stored, StringComparison.OrdinalIgnoreCase);
    }

    private static string ToProjectRelativeComparisonPath(string normalizedPath, string projectRoot)
    {
        var normalizedProjectRoot = NormalizeForComparison(projectRoot);
        if (!string.IsNullOrWhiteSpace(normalizedProjectRoot) &&
            normalizedPath.StartsWith(normalizedProjectRoot + "/", StringComparison.OrdinalIgnoreCase))
            return normalizedPath[(normalizedProjectRoot.Length + 1)..];

        const string containerProjectRoot = "/APP/PROJECT/";
        var containerRootIndex = normalizedPath.IndexOf(containerProjectRoot, StringComparison.OrdinalIgnoreCase);
        if (containerRootIndex >= 0) return normalizedPath[(containerRootIndex + containerProjectRoot.Length)..];

        return normalizedPath;
    }

    private static string NormalizeForComparison(string path)
    {
        return (path ?? string.Empty)
            .Replace('\\', '/')
            .Trim()
            .TrimEnd('/')
            .ToUpperInvariant();
    }
}
