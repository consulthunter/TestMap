using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TestMap.Persistence.Ef.Entities.MutationTesting;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Entities.Code;

namespace TestMap.Persistence.Ef.Configuration.Entities.MutationTesting;

public class MutationTestingReportEntityConfiguration : IEntityTypeConfiguration<MutationTestingReportEntity>
{
    public void Configure(EntityTypeBuilder<MutationTestingReportEntity> builder)
    {
        builder.ToTable("mutation_testing_reports");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.TestRunId).HasColumnName("test_run_id");
        builder.Property(x => x.ExperimentRunId).HasColumnName("experiment_run_id");
        builder.Property(x => x.ScopeKind).HasColumnName("scope_kind").IsRequired();
        builder.Property(x => x.IsBaseline).HasColumnName("is_baseline").IsRequired();
        builder.Property(x => x.ReportRole).HasColumnName("report_role")
            .HasDefaultValue(TestMap.Models.Testing.TestReportRole.RepositoryBaseline).IsRequired();
        builder.Property(x => x.SourceProjectId).HasColumnName("source_project_id");
        builder.Property(x => x.TestProjectId).HasColumnName("test_project_id");
        builder.Property(x => x.TargetFramework).HasColumnName("target_framework").IsRequired();
        builder.Property(x => x.SchemaVersion).HasColumnName("schema_version").IsRequired();
        builder.Property(x => x.ProjectRoot).HasColumnName("project_root").IsRequired();
        builder.Property(x => x.MutationScore).HasColumnName("mutation_score").IsRequired();
        builder.Property(x => x.ReportPath).HasColumnName("report_path");
        builder.Property(x => x.RanAllTests).HasColumnName("ran_all_tests").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");

        builder.HasOne(x => x.TestRun)
            .WithMany(x => x.MutationTestingReports)
            .HasForeignKey(x => x.TestRunId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.Results)
            .WithOne(x => x.MutationTestingReport)
            .HasForeignKey(x => x.MutationTestingReportId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => x.TestRunId);
        builder.HasIndex(x => new
        {
            x.ExperimentRunId,
            x.ScopeKind,
            x.ReportRole,
            x.SourceProjectId,
            x.TestProjectId,
            x.TargetFramework
        });
        builder.BelongsTo<ExperimentRunEntity>(nameof(MutationTestingReportEntity.ExperimentRunId));
        builder.MayKnow<CSharpProjectEntity>(
            nameof(MutationTestingReportEntity.SourceProjectId), nameof(MutationTestingReportEntity.TestProjectId));
    }
}
