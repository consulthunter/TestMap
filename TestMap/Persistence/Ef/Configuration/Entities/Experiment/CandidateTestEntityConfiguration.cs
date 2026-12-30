using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Entities.Experiment;

namespace TestMap.Persistence.Ef.Configuration.Entities.Experiment;

public class CandidateTestEntityConfiguration : IEntityTypeConfiguration<CandidateTestEntity>
{
    public void Configure(EntityTypeBuilder<CandidateTestEntity> builder)
    {
        builder.ToTable("candidate_tests");

        builder.HasKey(x => new { x.CandidateInventoryId, x.TestMemberId });

        builder.Property(x => x.CandidateInventoryId).HasColumnName("candidate_inventory_id");
        builder.Property(x => x.TestMemberId).HasColumnName("test_member_id");

        builder.Needs<MemberEntity>(nameof(CandidateTestEntity.TestMemberId));
    }
}
