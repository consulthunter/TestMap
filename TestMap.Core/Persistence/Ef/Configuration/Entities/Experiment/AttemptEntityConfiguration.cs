using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Entities.Testing;

namespace TestMap.Persistence.Ef.Configuration.Entities.Experiment;

public sealed class AttemptEntityConfiguration : IEntityTypeConfiguration<AttemptEntity>
{
    public void Configure(EntityTypeBuilder<AttemptEntity> builder)
    {
        builder.ToTable("attempts", table =>
            table.HasCheckConstraint("CK_attempts_kind", $"kind IN ('{AttemptKind.Model}', '{AttemptKind.Agent}')"));
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.Kind).HasColumnName("kind").IsRequired();
        builder.Property(x => x.ExperimentMatrixWorkItemId).HasColumnName("experiment_matrix_work_item_id");
        builder.Property(x => x.CandidateMethodId).HasColumnName("candidate_method_id").IsRequired();
        builder.Property(x => x.AttemptNumber).HasColumnName("attempt_number").IsRequired();
        builder.Property(x => x.ParentAttemptId).HasColumnName("parent_attempt_id");

        builder.Property(x => x.BaselineTestRunId).HasColumnName("baseline_test_run_id");
        builder.Property(x => x.AccessPathJson).HasColumnName("access_path_json");
        builder.Property(x => x.TimeoutSeconds).HasColumnName("timeout_seconds");
        builder.Property(x => x.ImageName).HasColumnName("image_name");

        builder.Property(x => x.ToolVersion).HasColumnName("tool_version");
        builder.Property(x => x.ReportedModel).HasColumnName("reported_model");
        builder.Property(x => x.InputTokens).HasColumnName("input_tokens");
        builder.Property(x => x.OutputTokens).HasColumnName("output_tokens");
        builder.Property(x => x.UsageStatus).HasColumnName("usage_status").IsRequired();
        builder.Property(x => x.UsageSource).HasColumnName("usage_source");
        builder.Property(x => x.UsagePolicyVersion).HasColumnName("usage_policy_version");
        builder.Property(x => x.StartedAt).HasColumnName("started_at").IsRequired();
        builder.Property(x => x.EndedAt).HasColumnName("ended_at");
        builder.Property(x => x.GenerationSeconds).HasColumnName("generation_seconds");
        builder.Property(x => x.ValidationSeconds).HasColumnName("validation_seconds");
        builder.Property(x => x.TotalSeconds).HasColumnName("total_seconds");

        builder.Property(x => x.Status).HasColumnName("status").IsRequired();
        builder.Property(x => x.ExitCode).HasColumnName("exit_code");
        builder.Property(x => x.WorkspaceIntegrityStatus).HasColumnName("workspace_integrity_status").IsRequired();
        builder.Property(x => x.Compiled).HasColumnName("compiled");
        builder.Property(x => x.Passed).HasColumnName("passed");
        builder.Property(x => x.Outcome).HasColumnName("outcome");
        builder.Property(x => x.FailureKind).HasColumnName("failure_kind");
        builder.Property(x => x.FailureStage).HasColumnName("failure_stage");
        builder.Property(x => x.FailureCategory).HasColumnName("failure_category");
        builder.Property(x => x.FailureSummary).HasColumnName("failure_summary");
        builder.Property(x => x.ErrorMessage).HasColumnName("error_message");

        builder.Property(x => x.TestRunId).HasColumnName("test_run_id");
        builder.Property(x => x.CoverageBefore).HasColumnName("coverage_before");
        builder.Property(x => x.CoverageAfter).HasColumnName("coverage_after");
        builder.Property(x => x.CoverageMeasurementStatus).HasColumnName("coverage_measurement_status").IsRequired();
        builder.Property(x => x.MutationScoreBefore).HasColumnName("mutation_score_before");
        builder.Property(x => x.MutationScoreAfter).HasColumnName("mutation_score_after");
        builder.Property(x => x.MutationMeasurementStatus).HasColumnName("mutation_measurement_status").IsRequired();
        builder.Property(x => x.MeasurementPolicyVersion).HasColumnName("measurement_policy_version");

        builder.Property(x => x.Answer).HasColumnName("answer");
        builder.Property(x => x.PatchApplicationOutcome).HasColumnName("patch_application_outcome");
        builder.Property(x => x.ModifiedFilePath).HasColumnName("modified_file_path");
        builder.Property(x => x.ModifiedFileContents).HasColumnName("modified_file_contents");
        builder.Property(x => x.ArtifactPath).HasColumnName("artifact_path");
        builder.Property(x => x.ChangedFilesCount).HasColumnName("changed_files_count");
        builder.Property(x => x.ProductionFilesChanged).HasColumnName("production_files_changed");
        builder.Property(x => x.TestFilesChanged).HasColumnName("test_files_changed");
        builder.Property(x => x.ProjectFilesChanged).HasColumnName("project_files_changed");
        builder.Property(x => x.DeletedFilesCount).HasColumnName("deleted_files_count");

        builder.HasOne(x => x.CandidateMethod)
            .WithMany()
            .HasForeignKey(x => x.CandidateMethodId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.ExperimentMatrixWorkItem)
            .WithMany()
            .HasForeignKey(x => x.ExperimentMatrixWorkItemId)
            .OnDelete(DeleteBehavior.SetNull);
        builder.HasMany(x => x.Steps)
            .WithOne()
            .HasForeignKey(x => x.AttemptId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(x => x.Tests)
            .WithOne()
            .HasForeignKey(x => x.AttemptId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(x => x.Checks)
            .WithOne()
            .HasForeignKey(x => x.AttemptId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Needs<AttemptEntity>(nameof(AttemptEntity.ParentAttemptId));
        builder.Needs<TestRunEntity>(nameof(AttemptEntity.BaselineTestRunId), nameof(AttemptEntity.TestRunId));

        builder.HasIndex(x => new { x.ExperimentMatrixWorkItemId, x.AttemptNumber }).IsUnique();
    }
}

public sealed class AttemptStepEntityConfiguration : IEntityTypeConfiguration<AttemptStepEntity>
{
    public void Configure(EntityTypeBuilder<AttemptStepEntity> builder)
    {
        builder.ToTable("attempt_steps");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.AttemptId).HasColumnName("attempt_id").IsRequired();
        builder.Property(x => x.StepOrder).HasColumnName("step_order").IsRequired();
        builder.Property(x => x.StepName).HasColumnName("step_name").IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").IsRequired();
        builder.Property(x => x.SkipReason).HasColumnName("skip_reason");
        builder.Property(x => x.StartedAt).HasColumnName("started_at");
        builder.Property(x => x.EndedAt).HasColumnName("ended_at");
        builder.Property(x => x.Prompt).HasColumnName("prompt");
        builder.Property(x => x.Response).HasColumnName("response");
        builder.Property(x => x.Success).HasColumnName("success").IsRequired();
        builder.Property(x => x.ErrorMessage).HasColumnName("error_message");
        builder.Property(x => x.InputTokens).HasColumnName("input_tokens");
        builder.Property(x => x.OutputTokens).HasColumnName("output_tokens");
        builder.Property(x => x.UsageStatus).HasColumnName("usage_status").IsRequired();
        builder.Property(x => x.UsageSource).HasColumnName("usage_source");
        builder.Property(x => x.UsagePolicyVersion).HasColumnName("usage_policy_version");
    }
}

public sealed class AttemptTestEntityConfiguration : IEntityTypeConfiguration<AttemptTestEntity>
{
    public void Configure(EntityTypeBuilder<AttemptTestEntity> builder)
    {
        builder.ToTable("attempt_tests");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.AttemptId).HasColumnName("attempt_id").IsRequired();
        builder.Property(x => x.TestName).HasColumnName("test_name").IsRequired();
        builder.Property(x => x.MemberId).HasColumnName("member_id");
        builder.Property(x => x.SourceTestMappingId).HasColumnName("source_test_mapping_id");

        builder.Needs<MemberEntity>(nameof(AttemptTestEntity.MemberId));
        builder.MayKnow<SourceTestMappingEntity>(nameof(AttemptTestEntity.SourceTestMappingId));
        builder.HasIndex(x => new { x.AttemptId, x.MemberId }).IsUnique();
    }
}

public sealed class AttemptCheckEntityConfiguration : IEntityTypeConfiguration<AttemptCheckEntity>
{
    public void Configure(EntityTypeBuilder<AttemptCheckEntity> builder)
    {
        builder.ToTable("attempt_checks");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.AttemptId).HasColumnName("attempt_id").IsRequired();
        builder.Property(x => x.Name).HasColumnName("name").IsRequired();
        builder.Property(x => x.Held).HasColumnName("held");
        builder.Property(x => x.BeforeValue).HasColumnName("before_value");
        builder.Property(x => x.AfterValue).HasColumnName("after_value");
        builder.Property(x => x.Detail).HasColumnName("detail").IsRequired();

        builder.HasIndex(x => new { x.AttemptId, x.Name }).IsUnique();
    }
}
