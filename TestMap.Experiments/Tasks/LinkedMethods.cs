using Microsoft.EntityFrameworkCore;
using TestMap.Experiments.Selection;
using TestMap.Models.Code;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Entities.Experiment;

namespace TestMap.Experiments.Tasks;

/// <summary>
/// For a task that chooses tests: the method of production code that each choice is measured with. It is one that the tests
/// are linked to.
/// </summary>
internal sealed class LinkedMethods
{
    private readonly ILookup<int, (SourceTestMappingEntity Link, MemberEntity Method)> _links;

    private LinkedMethods(ILookup<int, (SourceTestMappingEntity, MemberEntity)> links)
    {
        _links = links;
    }

    public static async Task<LinkedMethods> LoadAsync(
        TestMapDbContext database, IReadOnlyCollection<int> testIds, CancellationToken cancellationToken)
    {
        var rows = await (
                from link in database.SourceTestMappings.AsNoTracking()
                join method in database.Members.AsNoTracking() on link.SourceMemberId equals method.Id
                where EF.Parameter(testIds).Contains(link.TestMemberId) && !method.IsTestMember &&
                      method.OriginKind == MemberOrigin.Baseline
                select new { Link = link, Method = method })
            .ToListAsync(cancellationToken);
        return new LinkedMethods(rows.ToLookup(x => x.Link.TestMemberId, x => (x.Link, x.Method)));
    }

    /// <summary>
    /// The one that most of the tests are linked to. Of several, the one counts that is called directly, over the fewest steps,
    /// and of whose mutants a test runs most.
    /// </summary>
    public MemberEntity? Find(params IReadOnlyCollection<int> testIds)
    {
        var links = testIds.SelectMany(x => _links[x]).ToList();
        var tests = links.GroupBy(x => x.Method.Id)
            .ToDictionary(x => x.Key, x => x.Select(y => y.Link.TestMemberId).Distinct().Count());
        return links
            .OrderByDescending(x => tests[x.Method.Id])
            .ThenBy(x => x.Link.LinkKind)
            .ThenBy(x => x.Link.PathLength)
            .ThenByDescending(x => x.Link.MutantsReached ?? 0)
            .ThenBy(x => x.Method.Signature, StringComparer.Ordinal)
            .FirstOrDefault().Method;
    }

    public static CandidateMethod Describe(MemberEntity? method)
    {
        return new CandidateMethod
        {
            MemberId = method?.Id ?? 0,
            MethodName = method?.Name ?? string.Empty,
            Signature = method == null
                ? string.Empty
                : CandidateMethodFactory.ExtractMethodSignature(method.FullString, method.Name),
            SourceCode = method?.FullString ?? string.Empty,
            SelectionTime = DateTime.UtcNow
        };
    }
}
