using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.EntityFrameworkCore;
using TestMap.Persistence.Ef;
using CodeLocation = TestMap.Models.Code.Location;

namespace TestMap.Services.StaticAnalysis;

public sealed class RoslynMemberSymbolIndex
{
    private readonly Dictionary<int, RoslynMemberSymbolRow> _byId;
    private readonly Dictionary<string, List<RoslynMemberSymbolRow>> _byPathAndLine;
    private readonly Dictionary<string, List<RoslynMemberSymbolRow>> _byQualifiedName;
    private readonly Dictionary<string, List<RoslynMemberSymbolRow>> _bySignature;

    public RoslynMemberSymbolIndex(IReadOnlyCollection<RoslynMemberSymbolRow> rows)
    {
        _byId = rows.ToDictionary(row => row.MemberId);
        _byPathAndLine = rows
            .GroupBy(
                row => $"{RoslynAnalysisUtilities.NormalizePath(row.FilePath)}:{row.Location.StartLineNumber}",
                StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);
        _byQualifiedName = rows
            .GroupBy(
                row => $"{row.Namespace}.{row.ObjectName}.{row.Name}",
                StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        _bySignature = rows
            .Where(row => IsDocumentationId(row.Signature))
            .GroupBy(row => row.Signature, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
    }

    public IReadOnlyCollection<RoslynMemberSymbolRow> Rows => _byId.Values;
    public RoslynMemberSymbolRow this[int id] => _byId[id];
    public bool TryGet(int id, out RoslynMemberSymbolRow row) => _byId.TryGetValue(id, out row!);

    public static Task<List<RoslynMemberSymbolRow>> LoadRowsAsync(
        TestMapDbContext dbContext,
        int solutionId,
        CancellationToken cancellationToken = default)
    {
        return (
                from member in dbContext.Members.AsNoTracking()
                join sourceObject in dbContext.Objects.AsNoTracking()
                    on member.ObjectEntityId equals sourceObject.Id
                join sourceFile in dbContext.Files.AsNoTracking()
                    on sourceObject.FileId equals sourceFile.Id
                join sourceProject in dbContext.CSharpProjects.AsNoTracking()
                    on sourceFile.CSharpProjectId equals sourceProject.Id
                where sourceProject.SolutionId == solutionId
                select new RoslynMemberSymbolRow(
                    member.Id,
                    member.Name,
                    member.Kind,
                    member.FullString,
                    member.Modifiers,
                    member.IsTestMember,
                    member.IsGenerated,
                    member.ContentHash,
                    sourceObject.Name,
                    sourceObject.Namespace,
                    sourceObject.IsTestObject,
                    sourceObject.Kind,
                    sourceFile.FilePath,
                    sourceProject.FilePath,
                    sourceProject.BuildMetadata.IsTestCode,
                    member.Location,
                    member.Signature,
                    sourceObject.Signature))
            .ToListAsync(cancellationToken);
    }

    public RoslynMemberSymbolRow? TryResolve(ISymbol symbol)
    {
        symbol = RoslynAnalysisUtilities.NormalizeSymbol(symbol) ?? symbol;
        var location = symbol.Locations.FirstOrDefault(candidate =>
            candidate.IsInSource && candidate.SourceTree?.FilePath != null);
        var sourcePath = location == null
            ? null
            : RoslynAnalysisUtilities.NormalizePath(location.SourceTree!.FilePath);

        // Members are persisted under their documentation id, one row per overload, so an exact
        // id match names the overload that was called. Name and parameter count alone cannot tell
        // Append(string) from Append(bool).
        var documentationId = symbol.GetDocumentationCommentId();
        if (documentationId != null &&
            _bySignature.TryGetValue(documentationId, out var signatureCandidates))
        {
            var exact = signatureCandidates
                .Where(candidate => Matches(candidate, symbol))
                .OrderByDescending(candidate => sourcePath != null &&
                                                string.Equals(
                                                    RoslynAnalysisUtilities.NormalizePath(candidate.FilePath),
                                                    sourcePath,
                                                    StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(candidate => candidate.MemberId)
                .FirstOrDefault();
            if (exact != null) return exact;
        }

        if (location != null)
        {
            var span = location.GetLineSpan();
            var key = $"{sourcePath}:{span.StartLinePosition.Line}";
            if (_byPathAndLine.TryGetValue(key, out var lineCandidates))
            {
                var exact = lineCandidates
                    .Where(candidate => Matches(candidate, symbol))
                    .Where(candidate => !IsOtherDocumentedMember(candidate, documentationId))
                    .OrderBy(candidate => OverloadDistance(candidate, symbol))
                    .ThenByDescending(candidate => candidate.MemberId)
                    .FirstOrDefault();
                if (exact != null) return exact;
            }
        }

        var containingType = symbol.ContainingType;
        var qualifiedName = containingType == null
            ? string.Empty
            : $"{RoslynAnalysisUtilities.ResolveNamespace(containingType)}.{containingType.Name}.{RoslynAnalysisUtilities.ResolveMemberName(symbol)}";
        // A member is identified partly by its body, so a method that has been edited leaves an
        // earlier version behind under the same qualified name. Prefer the newest.
        return _byQualifiedName.TryGetValue(qualifiedName, out var candidates)
            ? candidates
                .Where(candidate => Matches(candidate, symbol))
                .Where(candidate => !IsOtherDocumentedMember(candidate, documentationId))
                .OrderBy(candidate => OverloadDistance(candidate, symbol))
                .ThenByDescending(candidate => candidate.MemberId)
                .FirstOrDefault()
            : null;
    }

    private static bool Matches(RoslynMemberSymbolRow candidate, ISymbol symbol)
    {
        return candidate.Kind == RoslynAnalysisUtilities.ResolveMemberKind(symbol) &&
               (candidate.Name == RoslynAnalysisUtilities.ResolveMemberName(symbol) ||
                symbol is IMethodSymbol { MethodKind: MethodKind.Constructor });
    }

    // A row persisted under a different documentation id is a different member (another
    // overload), never an older version of this one. Rows without such an id keep the name and
    // parameter-count fallback.
    private static bool IsOtherDocumentedMember(RoslynMemberSymbolRow candidate, string? documentationId)
    {
        return documentationId != null &&
               IsDocumentationId(candidate.Signature) &&
               !string.Equals(candidate.Signature, documentationId, StringComparison.Ordinal);
    }

    private static bool IsDocumentationId(string signature)
    {
        return signature.Length > 2 && signature[1] == ':' && signature[0] is 'M' or 'P' or 'F' or 'E' or 'T';
    }

    private static int OverloadDistance(RoslynMemberSymbolRow candidate, ISymbol symbol)
    {
        if (symbol is not IMethodSymbol method) return 0;
        var parsed = SyntaxFactory.ParseMemberDeclaration(candidate.FullString);
        var parameterCount = parsed switch
        {
            MethodDeclarationSyntax declaration => declaration.ParameterList.Parameters.Count,
            ConstructorDeclarationSyntax declaration => declaration.ParameterList.Parameters.Count,
            _ => -1
        };
        return parameterCount < 0 ? int.MaxValue : Math.Abs(parameterCount - method.Parameters.Length);
    }
}

public sealed record RoslynMemberSymbolRow(
    int MemberId,
    string Name,
    string Kind,
    string FullString,
    IReadOnlyList<string> Modifiers,
    bool IsTestMember,
    bool IsGenerated,
    string ContentHash,
    string ObjectName,
    string Namespace,
    bool IsTestObject,
    string ObjectKind,
    string FilePath,
    string ProjectPath,
    bool IsTestCode,
    CodeLocation Location,
    string Signature = "",
    string ObjectSignature = "")
{
    public bool IsProduction =>
        Kind is "method" or "property" or "field" or "constructor" &&
        !IsTestMember &&
        !IsGenerated &&
        !IsTestObject &&
        !IsTestCode &&
        !RoslynAnalysisUtilities.IsLikelyTestPath(FilePath) &&
        !RoslynAnalysisUtilities.IsLikelyTestPath(ProjectPath);

    public bool IsTestSupport =>
        IsTestObject ||
        IsTestCode ||
        RoslynAnalysisUtilities.IsLikelyTestPath(FilePath) ||
        RoslynAnalysisUtilities.IsLikelyTestPath(ProjectPath);
}
