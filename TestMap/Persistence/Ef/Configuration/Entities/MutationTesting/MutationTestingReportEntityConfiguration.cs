using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TestMap.Persistence.Ef.Entities.MutationTesting;

namespace TestMap.Persistence.Ef.Configuration.Entities.MutationTesting;

public class MutationTestingReportEntityConfiguration : IEntityTypeConfiguration<MutationTestingReportEntity>
{
    public void Configure(EntityTypeBuilder<MutationTestingReportEntity> builder)
    {
        builder.ToTable("mutation_testing_reports");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").IsRequired();
        builder.Property(x => x.TestRunId).HasColumnName("test_run_id");
        builder.Property(x => x.ExperimentRunId).HasColumnName("experiment_run_id");
        builder.Property(x => x.ScopeKind).HasColumnName("scope_kind").IsRequired();
        builder.Property(x => x.IsBaseline).HasColumnName("is_baseline").IsRequired();
        builder.Property(x => x.ReportRole).HasColumnName("report_role")
            .HasDefaultValue(TestMap.Models.Testing.TestReportRole.RepositoryBaseline).IsRequired();
        builder.Property(x => x.SourceProjectPath).HasColumnName("source_project_path").IsRequired();
        builder.Property(x => x.TestProjectPath).HasColumnName("test_project_path").IsRequired();
        builder.Property(x => x.TargetFramework).HasColumnName("target_framework").IsRequired();
        builder.Property(x => x.SchemaVersion).HasColumnName("schema_version").IsRequired();
        builder.Property(x => x.ProjectRoot).HasColumnName("project_root").IsRequired();
        builder.Property(x => x.MutationScore).HasColumnName("mutation_score").IsRequired();
        builder.Property(x => x.ReportPath).HasColumnName("report_path");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");

        builder.HasOne(x => x.TestRun)
            .WithMany(x => x.MutationTestingReports)
            .HasForeignKey(x => x.TestRunId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasMany(x => x.Mutants)
            .WithOne(x => x.MutationTestingReport)
            .HasForeignKey(x => x.MutationTestingReportId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => x.TestRunId);
        builder.HasIndex(x => new
        {
            x.ProjectId,
            x.ExperimentRunId,
            x.ScopeKind,
            x.ReportRole,
            x.SourceProjectPath,
            x.TestProjectPath,
            x.TargetFramework
        });
    }
}
