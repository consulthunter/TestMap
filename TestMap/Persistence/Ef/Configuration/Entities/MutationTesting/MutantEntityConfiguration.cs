using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TestMap.Models.Code;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Entities.MutationTesting;

namespace TestMap.Persistence.Ef.Configuration.Entities.MutationTesting;

public class MutantEntityConfiguration : IEntityTypeConfiguration<MutantEntity>
{
    public void Configure(EntityTypeBuilder<MutantEntity> builder)
    {
        builder.ToTable("mutants");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.MemberId).HasColumnName("member_id");
        builder.Property(x => x.FilePath).HasColumnName("file_path").IsRequired();
        builder.Property(x => x.StartLine).HasColumnName("start_line").IsRequired();
        builder.Property(x => x.StartColumn).HasColumnName("start_column").IsRequired();
        builder.Property(x => x.EndLine).HasColumnName("end_line").IsRequired();
        builder.Property(x => x.EndColumn).HasColumnName("end_column").IsRequired();
        builder.Property(x => x.MutatorName).HasColumnName("mutator_name").IsRequired();
        builder.Property(x => x.OriginalCode).HasColumnName("original_code").IsRequired();
        builder.Property(x => x.Replacement).HasColumnName("replacement").IsRequired();
        builder.Property(x => x.ContentHash).HasColumnName("content_hash").IsRequired();
        builder.Property(x => x.OriginKind).HasColumnName("origin_kind")
            .HasDefaultValue(MemberOrigin.Baseline).IsRequired();
        builder.Property(x => x.OriginAttemptId).HasColumnName("origin_attempt_id");
        builder.Needs<AttemptEntity>(nameof(MutantEntity.OriginAttemptId));

        builder.HasIndex(x => x.ContentHash).IsUnique();
        builder.MayKnow<MemberEntity>(nameof(MutantEntity.MemberId));
    }
}
