using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TestMap.Persistence.Ef.Entities.Code;

namespace TestMap.Persistence.Ef.Configuration.Entities.Code;

public class SolutionProjectEntityConfiguration : IEntityTypeConfiguration<SolutionProjectEntity>
{
    public void Configure(EntityTypeBuilder<SolutionProjectEntity> builder)
    {
        builder.ToTable("solution_projects");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.SolutionId).HasColumnName("solution_id").IsRequired();
        builder.Property(x => x.ProjectId).HasColumnName("project_id").IsRequired();
        builder.BelongsTo<CSharpSolutionEntity>(nameof(SolutionProjectEntity.SolutionId));
        builder.BelongsTo<CSharpProjectEntity>(nameof(SolutionProjectEntity.ProjectId));
        builder.HasIndex(x => new { x.SolutionId, x.ProjectId }).IsUnique();
    }
}
