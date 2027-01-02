using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TestMap.Persistence.Ef.Entities.MutationTesting;

namespace TestMap.Persistence.Ef.Configuration.Entities.MutationTesting;

public class MutantResultEntityConfiguration : IEntityTypeConfiguration<MutantResultEntity>
{
    public void Configure(EntityTypeBuilder<MutantResultEntity> builder)
    {
        builder.ToTable("mutant_results");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.MutationTestingReportId).HasColumnName("mutation_testing_report_id").IsRequired();
        builder.Property(x => x.MutantId).HasColumnName("mutant_id").IsRequired();
        builder.Property(x => x.StrykerMutantId).HasColumnName("stryker_mutant_id").IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").IsRequired();
        builder.Property(x => x.StatusReason).HasColumnName("status_reason").IsRequired();
        builder.Property(x => x.IsStatic).HasColumnName("is_static").IsRequired();
        builder.Property(x => x.OtherTestsReached).HasColumnName("other_tests_reached");
        builder.Property(x => x.OtherTestsKilled).HasColumnName("other_tests_killed");

        builder.HasOne(x => x.Mutant).WithMany().HasForeignKey(x => x.MutantId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(x => x.Tests).WithOne().HasForeignKey(x => x.MutantResultId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.MutantId, x.MutationTestingReportId }).IsUnique();
        builder.HasIndex(x => x.MutationTestingReportId);
    }
}
