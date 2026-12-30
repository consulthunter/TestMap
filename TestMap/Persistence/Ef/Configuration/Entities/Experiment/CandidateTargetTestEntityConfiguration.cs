using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Entities.Experiment;

namespace TestMap.Persistence.Ef.Configuration.Entities.Experiment;

public class CandidateTargetTestEntityConfiguration : IEntityTypeConfiguration<CandidateTargetTestEntity>
{
    public void Configure(EntityTypeBuilder<CandidateTargetTestEntity> builder)
    {
        builder.ToTable("candidate_target_tests");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.CandidateInventoryId).HasColumnName("candidate_inventory_id").IsRequired();
        builder.Property(x => x.TestMemberId).HasColumnName("test_member_id").IsRequired();

        builder.HasIndex(x => new { x.CandidateInventoryId, x.TestMemberId }).IsUnique();
        builder.Needs<MemberEntity>(nameof(CandidateTargetTestEntity.TestMemberId));
    }
}
