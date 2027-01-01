using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TestMap.Persistence.Ef.Entities.Coverage;

namespace TestMap.Persistence.Ef.Configuration.Entities.Coverage;

public class CoverageGapEntityConfiguration : IEntityTypeConfiguration<CoverageGapEntity>
{
    public void Configure(EntityTypeBuilder<CoverageGapEntity> builder)
    {
        builder.ToTable("coverage_gaps");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.MemberCoverageId).HasColumnName("member_coverage_id").IsRequired();
        builder.Property(x => x.LineNumber).HasColumnName("line_number").IsRequired();
        builder.Property(x => x.Hits).HasColumnName("hits").IsRequired();
        builder.Property(x => x.ConditionCoverage).HasColumnName("condition_coverage").IsRequired();
        builder.Property(x => x.GapKind).HasColumnName("gap_kind").HasMaxLength(50).IsRequired();
        builder.Property(x => x.SourceText).HasColumnName("source_text").IsRequired();

        builder.HasIndex(x => new { x.MemberCoverageId, x.LineNumber, x.GapKind })
            .IsUnique();
        builder.HasOne(x => x.MemberCoverage)
            .WithMany()
            .HasForeignKey(x => x.MemberCoverageId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}