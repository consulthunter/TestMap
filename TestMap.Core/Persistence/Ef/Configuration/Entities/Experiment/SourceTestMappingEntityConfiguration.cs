using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Entities.Code;

namespace TestMap.Persistence.Ef.Configuration.Entities.Experiment;

public class SourceTestMappingEntityConfiguration : IEntityTypeConfiguration<SourceTestMappingEntity>
{
    public void Configure(EntityTypeBuilder<SourceTestMappingEntity> builder)
    {
        builder.ToTable("source_test_mappings");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.SourceMemberId).HasColumnName("source_member_id").IsRequired();
        builder.Property(x => x.TestMemberId).HasColumnName("test_member_id").IsRequired();
        builder.Property(x => x.LinkKind)
            .HasColumnName("link_kind")
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired();
        builder.Property(x => x.AccessPathStrategy).HasColumnName("access_path_strategy");
        builder.Property(x => x.PathLength).HasColumnName("path_length").IsRequired();
        builder.Property(x => x.StrykerAgrees).HasColumnName("stryker_agrees");
        builder.Property(x => x.MutantsReached).HasColumnName("mutants_reached");
        builder.Property(x => x.Summary).HasColumnName("summary");
        builder.Property(x => x.ResolverVersion).HasColumnName("resolver_version").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();

        builder.HasIndex(x => x.TestMemberId);
        builder.HasIndex(x => new { x.SourceMemberId, x.TestMemberId })
            .IsUnique();
        builder.BelongsTo<MemberEntity>(
            nameof(SourceTestMappingEntity.SourceMemberId), nameof(SourceTestMappingEntity.TestMemberId));
    }
}
