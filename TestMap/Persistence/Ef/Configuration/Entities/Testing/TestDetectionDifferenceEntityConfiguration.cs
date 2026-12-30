using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Entities.Testing;

namespace TestMap.Persistence.Ef.Configuration.Entities.Testing;

public class TestDetectionDifferenceEntityConfiguration : IEntityTypeConfiguration<TestDetectionDifferenceEntity>
{
    public void Configure(EntityTypeBuilder<TestDetectionDifferenceEntity> builder)
    {
        builder.ToTable("test_detection_differences");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.TestRunId).HasColumnName("test_run_id").IsRequired();
        builder.Property(x => x.Kind).HasColumnName("kind").IsRequired();
        builder.Property(x => x.Test).HasColumnName("test").IsRequired();
        builder.Property(x => x.TestProjectId).HasColumnName("test_project_id");
        builder.Property(x => x.TestAssembly).HasColumnName("test_assembly").IsRequired();
        builder.Property(x => x.MemberId).HasColumnName("member_id");
        builder.Property(x => x.Reason).HasColumnName("reason").IsRequired();

        builder.HasOne<MemberEntity>()
            .WithMany()
            .HasForeignKey(x => x.MemberId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.BelongsTo<TestRunEntity>(nameof(TestDetectionDifferenceEntity.TestRunId));
        builder.BelongsTo<CSharpProjectEntity>(nameof(TestDetectionDifferenceEntity.TestProjectId));
    }
}
