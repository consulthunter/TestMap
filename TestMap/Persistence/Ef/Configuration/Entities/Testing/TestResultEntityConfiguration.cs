using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TestMap.Persistence.Ef.Entities.Testing;
using TestMap.Persistence.Ef.Entities.Code;

namespace TestMap.Persistence.Ef.Configuration.Entities.Testing;

public class TestResultEntityConfiguration : IEntityTypeConfiguration<TestResultEntity>
{
    public void Configure(EntityTypeBuilder<TestResultEntity> builder)
    {
        builder.ToTable("test_results");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.TestRunId).HasColumnName("test_run_id").IsRequired();
        builder.Property(x => x.MethodId).HasColumnName("method_id");
        builder.Property(x => x.TestProjectId).HasColumnName("test_project_id");
        builder.Property(x => x.TestAssembly).HasColumnName("test_assembly").IsRequired();
        builder.Property(x => x.TargetFramework).HasColumnName("target_framework").IsRequired();
        builder.Property(x => x.TestId).HasColumnName("test_id").IsRequired();
        builder.Property(x => x.ResultFile).HasColumnName("result_file").IsRequired();
        builder.Property(x => x.RepeatNumber).HasColumnName("repeat_number").IsRequired();
        builder.Property(x => x.TestName).HasColumnName("test_name").IsRequired();
        builder.Property(x => x.Outcome).HasColumnName("outcome").IsRequired();
        builder.Property(x => x.Duration).HasColumnName("duration").IsRequired();
        builder.Property(x => x.ErrorMessage).HasColumnName("error_message");

        builder.HasOne(x => x.TestRun)
            .WithMany(x => x.Results)
            .HasForeignKey(x => x.TestRunId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.MethodId, x.TestRunId });
        builder.MayKnow<MemberEntity>(nameof(TestResultEntity.MethodId));
        builder.MayKnow<CSharpProjectEntity>(nameof(TestResultEntity.TestProjectId));
        builder.HasIndex(x => new
            {
                x.TestRunId, x.TestAssembly, x.TargetFramework, x.TestId, x.ResultFile, x.RepeatNumber
            })
            .IsUnique();
    }
}
