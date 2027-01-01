using Microsoft.EntityFrameworkCore;
using TestMap.Models.Code;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Mapping.Code;

namespace TestMap.Persistence.Ef.Repositories.Code;

public class MemberRepository
{
    private readonly TestMapDbContext _context;

    public MemberRepository(TestMapDbContext context)
    {
        _context = context;
    }

    /// <summary>The members of the repository, without those that an attempt added or changed.</summary>
    public async Task<List<MemberModel>> GetBaselineAsync()
    {
        var entities = await _context.Members.OfOrigin(MemberAnalysisOrigin.Baseline()).ToListAsync();
        return entities.Select(x => x.ToDomain()).ToList();
    }

    public async Task<int> InsertOrUpdateAsync(MemberModel model)
    {
        var baseline = await _context.Members.FirstOrDefaultAsync(x =>
            x.ObjectEntityId == model.ObjectEntityId &&
            x.Signature == model.Signature &&
            x.OriginKind == MemberOrigin.Baseline);

        // Attempt-time analysis must not rewrite baseline evidence. Unchanged members reuse the
        // baseline row; changed/new members are versioned within their originating attempt.
        if (model.OriginKind != MemberOrigin.Baseline && baseline?.ContentHash == model.ContentHash)
            return baseline.Id;

        var existing = model.OriginKind == MemberOrigin.Baseline
            ? baseline
            : await _context.Members.FirstOrDefaultAsync(x =>
                x.ObjectEntityId == model.ObjectEntityId &&
                x.Signature == model.Signature &&
                x.OriginKind == model.OriginKind &&
                x.OriginAttemptId == model.OriginAttemptId);

        if (existing != null)
        {
            if (HasChanged(existing, model))
            {
                existing.ObjectEntityId = model.ObjectEntityId;
                existing.Name = model.Name;
                existing.Kind = model.Kind;
                existing.Attributes = model.Attributes;
                existing.Modifiers = model.Modifiers;
                existing.FullString = model.FullString;
                existing.IsGenerated = model.IsGenerated;
                existing.IsTestMember = model.IsTestMember;
                existing.TestFramework = model.TestFramework;
                existing.TestDetection = model.TestDetection;
                existing.TestDetectionReason = model.TestDetectionReason;
                existing.Location = model.Location;
                existing.ContentHash = model.ContentHash;
                existing.Signature = model.Signature;
                existing.OriginKind = model.OriginKind;
                existing.OriginAttemptId = model.OriginAttemptId;
                await _context.SaveChangesAsync();
            }

            return existing.Id;
        }

        var entity = model.ToEntity();
        entity.ContentHash = model.ContentHash;
        _context.Members.Add(entity);
        await _context.SaveChangesAsync();
        return entity.Id;
    }

    private static bool HasChanged(Entities.Code.MemberEntity entity, MemberModel model)
    {
        return entity.ObjectEntityId != model.ObjectEntityId ||
               entity.Name != model.Name ||
               entity.Kind != model.Kind ||
               !entity.Attributes.SequenceEqual(model.Attributes) ||
               !entity.Modifiers.SequenceEqual(model.Modifiers) ||
               entity.FullString != model.FullString ||
               entity.IsGenerated != model.IsGenerated ||
               entity.IsTestMember != model.IsTestMember ||
               entity.TestFramework != model.TestFramework ||
               entity.TestDetection != model.TestDetection ||
               entity.TestDetectionReason != model.TestDetectionReason ||
               entity.Location.StartLineNumber != model.Location.StartLineNumber ||
               entity.Location.BodyStartPosition != model.Location.BodyStartPosition ||
               entity.Location.EndLineNumber != model.Location.EndLineNumber ||
               entity.Location.BodyEndPosition != model.Location.BodyEndPosition ||
               entity.ContentHash != model.ContentHash ||
               entity.Signature != model.Signature ||
               entity.OriginKind != model.OriginKind ||
               entity.OriginAttemptId != model.OriginAttemptId;
    }
}
