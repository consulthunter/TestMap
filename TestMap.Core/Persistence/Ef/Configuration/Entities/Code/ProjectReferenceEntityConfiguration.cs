using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TestMap.Persistence.Ef.Entities.Code;

namespace TestMap.Persistence.Ef.Configuration.Entities.Code;

public class ProjectReferenceEntityConfiguration : IEntityTypeConfiguration<ProjectReferenceEntity>
{
    public void Configure(EntityTypeBuilder<ProjectReferenceEntity> builder)
    {
        builder.ToTable("project_references");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").IsRequired();
        builder.Property(x => x.ReferencedProjectId).HasColumnName("referenced_project_id").IsRequired();
        builder.BelongsTo<CSharpProjectEntity>(nameof(ProjectReferenceEntity.ProjectId));
        builder.BelongsTo<CSharpProjectEntity>(nameof(ProjectReferenceEntity.ReferencedProjectId));
        builder.HasIndex(x => new { x.ProjectId, x.ReferencedProjectId }).IsUnique();
    }
}
