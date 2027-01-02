using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Entities.Testing;
using TestMap.Persistence.Ef.Entities.Code;

namespace TestMap.Persistence.Ef.Configuration.Entities.Experiment;

public class CandidateInventoryEntityConfiguration : IEntityTypeConfiguration<CandidateInventoryEntity>
{
    public void Configure(EntityTypeBuilder<CandidateInventoryEntity> builder)
    {
        // What was looked at has to be there: the method, the test, or the name of the rest.
        builder.ToTable("candidate_inventory", table => table.HasCheckConstraint(
            "CK_candidate_inventory_subject",
            $"""
             (subject_kind = '{SubjectKind.Method}' AND source_member_id IS NOT NULL AND subject_name IS NULL)
             OR (subject_kind = '{SubjectKind.Test}' AND existing_test_member_id IS NOT NULL AND subject_name IS NULL)
             OR (subject_kind IN ('{SubjectKind.TestGroup}', '{SubjectKind.Bug}') AND subject_name IS NOT NULL)
             """));

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.ExperimentRunId).HasColumnName("experiment_run_id");
        builder.Property(x => x.Task).HasColumnName("task").IsRequired();
        builder.Property(x => x.SubjectKind).HasColumnName("subject_kind").IsRequired();
        builder.Property(x => x.SubjectName).HasColumnName("subject_name");
        builder.Property(x => x.SourceMemberId).HasColumnName("source_member_id");
        builder.Property(x => x.SourceTestMappingId).HasColumnName("source_test_mapping_id");
        builder.Property(x => x.ExistingTestMemberId).HasColumnName("existing_test_member_id");
        builder.Property(x => x.SourceMethodName).HasColumnName("source_method_name").IsRequired();
        builder.Property(x => x.SourceMethodSignature).HasColumnName("source_method_signature").IsRequired();
        builder.Property(x => x.ExistingTestMethodName).HasColumnName("existing_test_method_name");
        builder.Property(x => x.InitialCoverage).HasColumnName("initial_coverage");
        builder.Property(x => x.HasCoverageGap).HasColumnName("has_coverage_gap");
        builder.Property(x => x.HasMutationGap).HasColumnName("has_mutation_gap");
        builder.Property(x => x.GapGroup).HasColumnName("gap_group");
        builder.Property(x => x.GapReason).HasColumnName("gap_reason").IsRequired();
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

        // A selection has each thing once. Several tests can have the same method.
        builder.HasIndex(x => x.ExperimentRunId);
        builder.HasIndex(x => new { x.ExperimentRunId, x.SourceMemberId })
            .HasDatabaseName("IX_candidate_inventory_method")
            .IsUnique()
            .HasFilter($"subject_kind = '{SubjectKind.Method}'");
        builder.HasIndex(x => new { x.ExperimentRunId, x.ExistingTestMemberId })
            .HasDatabaseName("IX_candidate_inventory_test")
            .IsUnique()
            .HasFilter($"subject_kind = '{SubjectKind.Test}'");
        builder.HasIndex(x => new { x.ExperimentRunId, x.SubjectName })
            .HasDatabaseName("IX_candidate_inventory_subject_name")
            .IsUnique()
            .HasFilter("subject_name IS NOT NULL");
        builder.HasIndex(x => x.SourceTestMappingId);

        builder.HasOne(x => x.SourceTestMapping)
            .WithMany()
            .HasForeignKey(x => x.SourceTestMappingId)
            .OnDelete(DeleteBehavior.SetNull);
        builder.HasMany(x => x.Tests)
            .WithOne()
            .HasForeignKey(x => x.CandidateInventoryId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.BelongsTo<ExperimentRunEntity>(nameof(CandidateInventoryEntity.ExperimentRunId));
        builder.Needs<MemberEntity>(
            nameof(CandidateInventoryEntity.SourceMemberId), nameof(CandidateInventoryEntity.ExistingTestMemberId));
        builder.Needs<TestRunEntity>(nameof(CandidateInventoryEntity.BaselineTestRunId));
    }
}
