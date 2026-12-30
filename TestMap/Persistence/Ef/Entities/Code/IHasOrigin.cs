using TestMap.Models.Code;

namespace TestMap.Persistence.Ef.Entities.Code;

/// <summary>
/// A row that describes code. It belongs to the repository or to the attempt that added it, and an attempt never
/// changes or removes a row of the repository.
/// </summary>
public interface IHasOrigin
{
    string OriginKind { get; }
    int? OriginAttemptId { get; }
}

public static class OriginQueries
{
    /// <summary>The rows that the repository, or this one attempt, added.</summary>
    public static IQueryable<T> OfOrigin<T>(this IQueryable<T> rows, MemberAnalysisOrigin origin)
        where T : class, IHasOrigin
    {
        var kind = origin.Kind;
        var attemptId = origin.AttemptId;
        return origin.IsBaseline
            ? rows.Where(x => x.OriginKind == MemberOrigin.Baseline)
            : rows.Where(x => x.OriginKind == kind && x.OriginAttemptId == attemptId);
    }

    /// <summary>The rows of the repository and of this attempt, but none of another attempt.</summary>
    public static IQueryable<T> SeenBy<T>(this IQueryable<T> rows, MemberAnalysisOrigin origin)
        where T : class, IHasOrigin
    {
        var kind = origin.Kind;
        var attemptId = origin.AttemptId;
        return origin.IsBaseline
            ? rows.OfOrigin(origin)
            : rows.Where(x => x.OriginKind == MemberOrigin.Baseline ||
                              (x.OriginKind == kind && x.OriginAttemptId == attemptId));
    }
}
