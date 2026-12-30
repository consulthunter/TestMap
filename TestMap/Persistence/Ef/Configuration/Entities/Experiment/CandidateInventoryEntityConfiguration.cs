using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Entities.Testing;
using TestMap.Persistence.Ef.Entities.Code;

namespace TestMap.Persistence.Ef.Configuration.Entities.Experiment;

public class CandidateInventoryEntityConfiguration : IEntityTypeConfiguration<CandidateInventoryEntity>
{
    public void Configure(EntityTypeBuilder<CandidateInventoryEntity> builder)
    {
        builder.ToTable("candidate_inventory");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.ExperimentRunId).HasColumnName("experiment_run_id");
        builder.Property(x => x.Objective).HasColumnName("objective").IsRequired();
        builder.Property(x => x.TargetKind).HasColumnName("target_kind").IsRequired();
        builder.Property(x => x.TargetName).HasColumnName("target_name").IsRequired();
        builder.Property(x => x.SourceMemberId).HasColumnName("source_member_id");
        builder.Property(x => x.SourceTestMappingId).HasColumnName("source_test_mapping_id");
        builder.Property(x => x.ExistingTestMemberId).HasColumnName("existing_test_member_id");
        builder.Property(x => x.SourceMethodName).HasColumnName("source_method_name").IsRequired();
        builder.Property(x => x.SourceMethodSignature).HasColumnName("source_method_signature").IsRequired();
        builder.Property(x => x.ExistingTestMethodName).HasColumnName("existing_test_method_name");
        builder.Property(x => x.InitialCoverage).HasColumnName("initial_coverage").IsRequired();
        builder.Property(x => x.ComplexityScore).HasColumnName("complexity_score").IsRequired();
        builder.Property(x => x.SelectionStrategy).HasColumnName("selection_strategy").IsRequired();
        builder.Property(x => x.IsExperimentEligible).HasColumnName("is_experiment_eligible").IsRequired();
        builder.Property(x => x.IneligibilityReason).HasColumnName("ineligibility_reason");
        builder.Property(x => x.MetricDrivenScore).HasColumnName("metric_driven_score");
        builder.Property(x => x.ExpectedMetricDelta).HasColumnName("expected_metric_delta");
        builder.Property(x => x.MetricGuardrailStatus).HasColumnName("metric_guardrail_status");
        builder.Property(x => x.MetricSelectionReason).HasColumnName("metric_selection_reason");
        builder.Property(x => x.TestState).HasColumnName("test_state");
        builder.Property(x => x.RecommendedAction).HasColumnName("recommended_action");
        builder.Property(x => x.TestStateReason).HasColumnName("test_state_reason");
        builder.Property(x => x.SelectionTime).HasColumnName("selection_time").IsRequired();
        builder.Property(x => x.BaselineTestRunId).HasColumnName("baseline_test_run_id");
        builder.Property(x => x.ContextEvidenceKind).HasColumnName("context_evidence_kind");
        builder.Property(x => x.ContextEvidenceSummary).HasColumnName("context_evidence_summary");
        builder.Property(x => x.AccessPathStrategy).HasColumnName("access_path_strategy");
        builder.Property(x => x.TraceJson).HasColumnName("trace_json");

        builder.HasIndex(x => new { x.ExperimentRunId, x.SourceMemberId }).IsUnique();
        builder.HasIndex(x => x.SourceTestMappingId);

        builder.HasMany(x => x.TargetTests)
            .WithOne()
            .HasForeignKey(x => x.CandidateInventoryId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.SourceTestMapping)
            .WithMany()
            .HasForeignKey(x => x.SourceTestMappingId)
            .OnDelete(DeleteBehavior.SetNull);
        builder.BelongsTo<ExperimentRunEntity>(nameof(CandidateInventoryEntity.ExperimentRunId));
        builder.Needs<MemberEntity>(
            nameof(CandidateInventoryEntity.SourceMemberId), nameof(CandidateInventoryEntity.ExistingTestMemberId));
        builder.Needs<TestRunEntity>(nameof(CandidateInventoryEntity.BaselineTestRunId));
    }
}
