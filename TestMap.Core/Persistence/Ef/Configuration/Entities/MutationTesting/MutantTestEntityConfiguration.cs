using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Entities.MutationTesting;

namespace TestMap.Persistence.Ef.Configuration.Entities.MutationTesting;

public class MutantTestEntityConfiguration : IEntityTypeConfiguration<MutantTestEntity>
{
    /// <summary>By far the largest table. <see cref="LayoutSqlGenerator"/> keeps its rows in the key only.</summary>
    public const string Table = "mutant_tests";

    public void Configure(EntityTypeBuilder<MutantTestEntity> builder)
    {
        builder.ToTable(Table);

        builder.HasKey(x => new { x.MutantResultId, x.TestMemberId });

        builder.Property(x => x.MutantResultId).HasColumnName("mutant_result_id");
        builder.Property(x => x.TestMemberId).HasColumnName("test_member_id");
        builder.Property(x => x.Killed).HasColumnName("killed").IsRequired();

        builder.BelongsTo<MemberEntity>(nameof(MutantTestEntity.TestMemberId));
    }
}
