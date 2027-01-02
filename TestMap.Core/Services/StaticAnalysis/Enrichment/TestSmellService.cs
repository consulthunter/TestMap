using Microsoft.EntityFrameworkCore;
using TestMap.App;
using TestMap.Models.Code;
using TestMap.Models.Results;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Entities.Testing;
using TestMap.Persistence.Ef.Mappings;
using TestMap.Persistence.Ef.Repositories.Testing;
using XNoseNext.Core;
using XNoseNext.Core.Findings;

namespace TestMap.Services.StaticAnalysis.Enrichment;

/// <summary>A test smell as it is in the code now, whoever wrote that.</summary>
/// <param name="Path">The file, as <see cref="TestSmellService.NormalizePath"/> writes it.</param>
/// <param name="Line">Where the test starts, or the class when it is a smell of the whole class. Counted from 0.</param>
/// <param name="TypeName">Null for a smell of a whole class, like the next one.</param>
public sealed record FoundSmell(string SmellId, string Message, string Path, int? Line, string? TypeName, string? MethodName);

public interface ITestSmellService
{
    /// <param name="solutionOrProjectPath">What to look at.</param>
    /// <param name="origin">
    /// Who the smells are for. Of an attempt, only the smells on types and members that it added or changed are saved.
    /// </param>
    /// <param name="cancellationToken">Stops the search.</param>
    /// <returns>Every smell of the code as it is now, also those that an attempt caused on code that it left alone.</returns>
    Task<IReadOnlyList<FoundSmell>> CollectAsync(
        string solutionOrProjectPath,
        MemberAnalysisOrigin? origin = null,
        CancellationToken cancellationToken = default);
}

public class TestSmellService : ITestSmellService
{
    private readonly ProjectContext _context;
    private readonly TestMapDbContext _dbContext;
    private readonly TestSmellRepository _testSmellRepository;
    private readonly TestSmellDetector _detector;
    private readonly IStaticAnalysisWorkspace _staticAnalysisWorkspace;

    public TestSmellService(
        ProjectContext context,
        TestMapDbContext dbContext,
        TestSmellRepository testSmellRepository,
        IStaticAnalysisWorkspace staticAnalysisWorkspace)
        : this(context, dbContext, testSmellRepository, staticAnalysisWorkspace, new TestSmellDetector())
    {
    }

    public TestSmellService(
        ProjectContext context,
        TestMapDbContext dbContext,
        TestSmellRepository testSmellRepository,
        IStaticAnalysisWorkspace staticAnalysisWorkspace,
        TestSmellDetector detector)
    {
        _context = context;
        _dbContext = dbContext;
        _testSmellRepository = testSmellRepository;
        _staticAnalysisWorkspace = staticAnalysisWorkspace;
        _detector = detector;
    }

    public async Task<IReadOnlyList<FoundSmell>> CollectAsync(
        string solutionOrProjectPath,
        MemberAnalysisOrigin? origin = null,
        CancellationToken cancellationToken = default)
    {
        origin ??= MemberAnalysisOrigin.Baseline();
        if (string.IsNullOrWhiteSpace(solutionOrProjectPath))
            throw new ArgumentException("Solution or project path is required.", nameof(solutionOrProjectPath));

        var result = Path.GetExtension(solutionOrProjectPath) switch
        {
            var extension when extension.Equals(".sln", StringComparison.OrdinalIgnoreCase) ||
                               extension.Equals(".slnx", StringComparison.OrdinalIgnoreCase)
                => await AnalyzeCachedSolutionAsync(solutionOrProjectPath, cancellationToken),
            var extension when extension.Equals(".csproj", StringComparison.OrdinalIgnoreCase)
                => await AnalyzeCachedProjectAsync(solutionOrProjectPath, cancellationToken),
            _ => await _detector.AnalyzeAsync(solutionOrProjectPath, cancellationToken)
        };

        var memberCandidates = await _dbContext.Members.OfOrigin(origin)
            .Join(
                _dbContext.Objects,
                member => member.ObjectEntityId,
                obj => obj.Id,
                (member, obj) => new { Member = member, Object = obj })
            .Where(x => x.Member.IsTestMember)
            .Join(
                _dbContext.Files,
                memberObject => memberObject.Object.FileId,
                file => file.Id,
                (memberObject, file) => new MemberCandidate(memberObject.Member, memberObject.Object, file))
            .ToListAsync(cancellationToken);
        var objectCandidates = await _dbContext.Objects.OfOrigin(origin)
            .Join(
                _dbContext.Files,
                obj => obj.FileId,
                file => file.Id,
                (obj, file) => new ObjectCandidate(obj, file))
            .ToListAsync(cancellationToken);
        var memberCandidatesByKey = memberCandidates
            .GroupBy(
                x => CreateMemberLookupKey(x.Object.Name, x.Member.Name),
                StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.ToList(), StringComparer.OrdinalIgnoreCase);
        var objectCandidatesByType = objectCandidates
            .GroupBy(x => x.Object.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.ToList(), StringComparer.OrdinalIgnoreCase);
        var existingSmells = await _dbContext.TestSmells
            .ToListAsync(cancellationToken);

        // Earlier passes keyed smells by position, so a method that shifted accumulated one row
        // per pass. Those rows are duplicates under the position-independent key: keep the
        // oldest and drop the rest so counts reflect the smells present, not how many times the
        // file has been re-analysed.
        var smellsByKey = new Dictionary<string, TestSmellEntity>(StringComparer.Ordinal);
        foreach (var group in existingSmells.GroupBy(CreateSmellKey, StringComparer.Ordinal))
        {
            var ordered = group.OrderBy(x => x.Id).ToList();
            smellsByKey[group.Key] = ordered[0];
            if (ordered.Count > 1 && origin.IsBaseline)
                _dbContext.TestSmells.RemoveRange(ordered.Skip(1));
        }

        foreach (var finding in result.Findings)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var memberId = ResolveMemberId(finding, memberCandidatesByKey, origin);
            var objectId = memberId == null
                ? ResolveObjectId(finding, objectCandidatesByType)
                : null;

            // It is on code that the attempt left alone. An attempt can cause a smell there, such as an assertion that
            // two tests now share, but that isn't a smell of the repository.
            if (!origin.IsBaseline && memberId == null && objectId == null) continue;

            if (memberId == null && finding.TestMethod != null)
                _context.Logger?.Warning(
                    "Could not resolve test smell {SmellId} to member {Type}.{Method} in {FilePath}:{Line}",
                    finding.SmellId,
                    finding.TestMethod.ContainingTypeName,
                    finding.TestMethod.MethodName,
                    finding.FileLocation.FilePath,
                    finding.FileLocation.Line);
            if (memberId == null && objectId == null && finding.TestMethod == null)
                _context.Logger?.Warning(
                    "Could not find the type of test smell {SmellId} in {FilePath}:{Line}",
                    finding.SmellId, finding.FileLocation.FilePath, finding.FileLocation.Line);

            UpsertSmell(
                CreateModel(finding, result.AnalyzedAtUtc, memberId, objectId),
                smellsByKey);
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
        return result.Findings
            .Select(x => new FoundSmell(
                x.SmellId,
                x.Message,
                NormalizePath(x.FileLocation.FilePath),
                (x.TestMethod?.Location.Line ?? x.FileLocation.Line) - 1,
                x.TestMethod?.ContainingTypeName,
                x.TestMethod?.MethodName))
            .ToList();
    }

    private static int? ResolveMemberId(
        TestSmellFinding finding,
        IReadOnlyDictionary<string, List<MemberCandidate>> memberCandidatesByKey,
        MemberAnalysisOrigin origin)
    {
        if (finding.TestMethod == null) return null;

        if (!memberCandidatesByKey.TryGetValue(
                CreateMemberLookupKey(finding.TestMethod.ContainingTypeName, finding.TestMethod.MethodName),
                out var candidates))
            return null;

        var normalizedFindingPath = NormalizePath(finding.FileLocation.FilePath);
        var lineZeroBased = finding.TestMethod.Location.Line is int line ? line - 1 : (int?)null;

        // The candidates of an attempt lack the repository's overload of the same name, so a smell of that one must not
        // go to the attempt's. The lines of an attempt's own members are those of the file as it is now.
        if (!origin.IsBaseline && lineZeroBased is { } current)
            candidates = candidates
                .Where(x => x.Member.Location.StartLineNumber <= current && current <= x.Member.Location.EndLineNumber)
                .ToList();

        // Overloads share a name, and the nearest line tells them apart.
        return candidates
            .Where(x => NormalizePath(x.File.FilePath) == normalizedFindingPath)
            .OrderBy(x => lineZeroBased == null
                ? 0
                : Math.Abs(x.Member.Location.StartLineNumber - lineZeroBased.Value))
            .ThenByDescending(x => x.Member.Id)
            .Select(x => (int?)x.Member.Id)
            .FirstOrDefault();
    }

    private static int? ResolveObjectId(
        TestSmellFinding finding,
        IReadOnlyDictionary<string, List<ObjectCandidate>> objectCandidatesByType)
    {
        // A smell of a whole class names no test, and so no class either.
        if (finding.TestMethod == null)
            return finding.FileLocation.Line is int position
                ? FindTypeAt(
                    objectCandidatesByType.Values.SelectMany(x => x)
                        .Where(x => NormalizePath(x.File.FilePath) == NormalizePath(finding.FileLocation.FilePath))
                        .Select(x => x.Object),
                    position - 1)
                : null;

        if (!objectCandidatesByType.TryGetValue(finding.TestMethod.ContainingTypeName, out var candidates)) return null;

        var normalizedFindingPath = NormalizePath(finding.FileLocation.FilePath);
        var lineZeroBased = finding.FileLocation.Line is int line ? line - 1 : (int?)null;

        return candidates
            .Where(x => NormalizePath(x.File.FilePath) == normalizedFindingPath)
            .OrderBy(x => lineZeroBased == null
                ? 0
                : Math.Abs(x.Object.Location.StartLineNumber - lineZeroBased.Value))
            .ThenByDescending(x => x.Object.Id)
            .Select(x => (int?)x.Object.Id)
            .FirstOrDefault();
    }

    /// <returns>The type of the file that has this line, counted from 0, or the innermost of several.</returns>
    internal static int? FindTypeAt(IEnumerable<ObjectEntity> typesOfFile, int line)
    {
        return typesOfFile
            .Where(x => x.Location.StartLineNumber <= line && line <= x.Location.EndLineNumber)
            .OrderBy(x => x.Location.EndLineNumber - x.Location.StartLineNumber)
            .ThenByDescending(x => x.Id)
            .Select(x => (int?)x.Id)
            .FirstOrDefault();
    }

    private static TestSmellModel CreateModel(
        TestSmellFinding finding,
        DateTimeOffset analyzedAtUtc,
        int? memberId,
        int? objectId)
    {
        return new TestSmellModel
        {
            MemberId = memberId,
            ObjectId = objectId,
            SmellId = finding.SmellId,
            SmellName = finding.SmellName,
            Message = finding.Message,
            Line = finding.FileLocation.Line,
            Column = finding.FileLocation.Column,
            ContainingTypeName = finding.TestMethod?.ContainingTypeName ?? string.Empty,
            TestMethodName = finding.TestMethod?.MethodName ?? string.Empty,
            AnalyzedAtUtc = analyzedAtUtc,
            CreatedAt = DateTime.UtcNow
        };
    }

    public static string NormalizePath(string path)
    {
        return Path.GetFullPath(path)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .ToUpperInvariant();
    }

    private async Task<TestSmellAnalysisResult> AnalyzeCachedSolutionAsync(
        string solutionPath,
        CancellationToken cancellationToken)
    {
        var solution = await _staticAnalysisWorkspace.OpenSolutionAsync(solutionPath, cancellationToken);
        return await _detector.AnalyzeAsync(solution, solutionPath, cancellationToken);
    }

    private async Task<TestSmellAnalysisResult> AnalyzeCachedProjectAsync(
        string projectPath,
        CancellationToken cancellationToken)
    {
        var project = await _staticAnalysisWorkspace.OpenProjectAsync(projectPath, cancellationToken);
        return await _detector.AnalyzeAsync(project, projectPath, cancellationToken);
    }

    private void UpsertSmell(
        TestSmellModel model,
        IDictionary<string, TestSmellEntity> smellsByKey)
    {
        var key = CreateSmellKey(model);
        if (smellsByKey.TryGetValue(key, out var existing))
        {
            if (TestSmellRepository.HasChanged(existing, model)) TestSmellRepository.Apply(existing, model);

            return;
        }

        var entity = model.ToEntity();
        _dbContext.TestSmells.Add(entity);
        smellsByKey[key] = entity;
    }

    private static string CreateMemberLookupKey(string containingTypeName, string methodName)
    {
        return containingTypeName + "::" + methodName;
    }

    private static string CreateSmellKey(TestSmellEntity entity)
    {
        return CreateSmellKey(
            entity.MemberId,
            entity.ObjectId,
            entity.SmellId,
            entity.Line,
            entity.Column);
    }

    private static string CreateSmellKey(TestSmellModel model)
    {
        return CreateSmellKey(
            model.MemberId,
            model.ObjectId,
            model.SmellId,
            model.Line,
            model.Column);
    }

    /// <summary>
    /// Identifies a smell by what it is and what it is on, deliberately excluding line and
    /// column. A test method moves whenever code is inserted above it, and keying on position
    /// made every such move look like a new smell: the same duplicate assertion on the same
    /// method accumulated a fresh row per analysis pass, inflating its reported count. Position
    /// is still recorded on the row, it just does not establish identity.
    /// </summary>
    private static string CreateSmellKey(
        int? memberId,
        int? objectId,
        string smellId,
        int? line,
        int? column)
    {
        return string.Join(
            "|",
            memberId?.ToString() ?? string.Empty,
            objectId?.ToString() ?? string.Empty,
            smellId);
    }

    private sealed record MemberCandidate(
        MemberEntity Member,
        ObjectEntity Object,
        FileEntity File);

    private sealed record ObjectCandidate(
        ObjectEntity Object,
        FileEntity File);
}
