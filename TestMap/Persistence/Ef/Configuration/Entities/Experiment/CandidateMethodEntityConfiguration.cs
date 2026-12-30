using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TestMap.Persistence.Ef.Entities.Experiment;

namespace TestMap.Persistence.Ef.Configuration.Entities.Experiment;

public class CandidateMethodEntityConfiguration : IEntityTypeConfiguration<CandidateMethodEntity>
{
    public void Configure(EntityTypeBuilder<CandidateMethodEntity> builder)
    {
        builder.ToTable("candidate_methods");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.ExperimentRunId).HasColumnName("experiment_run_id").IsRequired();
        builder.Property(x => x.CandidateInventoryId).HasColumnName("candidate_inventory_id").IsRequired();

        builder.HasOne(x => x.CandidateInventory)
            .WithMany()
            .HasForeignKey(x => x.CandidateInventoryId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.CandidateInventoryId);
        builder.HasIndex(x => new { x.ExperimentRunId, x.CandidateInventoryId }).IsUnique();
    }
}
