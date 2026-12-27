using Microsoft.EntityFrameworkCore;
using TestMap.Models.Code;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef.Entities.Testing;

namespace TestMap.Persistence.Ef.Repositories.Testing;

public class TestAssertionStrengthRepository
{
    private readonly TestMapDbContext _context;

    public TestAssertionStrengthRepository(TestMapDbContext context)
    {
        _context = context;
    }

    /// <summary>
    /// Saves the assertions of a test that is part of its project. The row of one of the repository's own
    /// tests is written when the repository is mined, and an attempt leaves it alone.
    /// </summary>
    public async Task SaveForMemberAsync(
        int memberId,
        AssertionCounts counts,
        MemberAnalysisOrigin origin,
        CancellationToken cancellationToken = default)
    {
        var entity = await _context.TestAssertionStrengths
            .FirstOrDefaultAsync(x => x.MemberId == memberId, cancellationToken);
        if (entity == null)
        {
            entity = new TestAssertionStrengthEntity { MemberId = memberId };
            _context.TestAssertionStrengths.Add(entity);
        }
        else if (origin.Kind != MemberOrigin.Baseline && await _context.Members.AnyAsync(
                     x => x.Id == memberId && x.OriginKind == MemberOrigin.Baseline, cancellationToken))
        {
            return;
        }

        Fill(entity, new TestAssertions(counts, AssertionBasis.Project));
        await _context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Saves the assertions of a generated test together with the run of that test.</summary>
    public async Task SaveForExecutionAsync(
        int generatedTestExecutionId,
        TestAssertions assertions,
        CancellationToken cancellationToken = default)
    {
        var entity = new TestAssertionStrengthEntity { GeneratedTestExecutionId = generatedTestExecutionId };
        Fill(entity, assertions);
        _context.TestAssertionStrengths.Add(entity);
        await _context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>The assertions of these tests. A test that wasn't measured has no entry.</summary>
    public async Task<IReadOnlyDictionary<int, TestAssertions>> GetForMembersAsync(
        IReadOnlyCollection<int> memberIds,
        CancellationToken cancellationToken = default)
    {
        var entities = await _context.TestAssertionStrengths
            .AsNoTracking()
            .Where(x => x.MemberId != null && memberIds.Contains(x.MemberId.Value))
            .ToListAsync(cancellationToken);
        return entities.ToDictionary(x => x.MemberId!.Value, Read);
    }

    private static void Fill(TestAssertionStrengthEntity entity, TestAssertions assertions)
    {
        var counts = assertions.Counts;
        entity.AssertionCount = counts.Total;
        entity.AssertionStrength = counts.Strength.ToString();
        entity.ExistenceCount = counts.Existence;
        entity.BooleanCount = counts.Boolean;
        entity.ValueCount = counts.Value;
        entity.ErrorCount = counts.Error;
        entity.ContainmentCount = counts.Containment;
        entity.TypeCount = counts.Type;
        entity.MockCount = counts.Mock;
        entity.SnapshotCount = counts.Snapshot;
        entity.UnknownCount = counts.Unknown;
        entity.AlwaysTrueCount = counts.AlwaysTrue;
        entity.HelperCount = counts.InHelpers;
        entity.Basis = assertions.Basis.ToString();
        entity.StrengthRules = AssertionCounts.RulesVersion;
    }

    private static TestAssertions Read(TestAssertionStrengthEntity entity)
    {
        var counts = new AssertionCounts
        {
            Existence = entity.ExistenceCount,
            Boolean = entity.BooleanCount,
            Value = entity.ValueCount,
            Error = entity.ErrorCount,
            Containment = entity.ContainmentCount,
            Type = entity.TypeCount,
            Mock = entity.MockCount,
            Snapshot = entity.SnapshotCount,
            Unknown = entity.UnknownCount,
            AlwaysTrue = entity.AlwaysTrueCount,
            InHelpers = entity.HelperCount
        };
        return new TestAssertions(counts, Enum.Parse<AssertionBasis>(entity.Basis));
    }
}
