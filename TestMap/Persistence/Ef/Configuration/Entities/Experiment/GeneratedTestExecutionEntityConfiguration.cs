using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Entities.Testing;
using TestMap.Persistence.Ef.Entities.Code;

namespace TestMap.Persistence.Ef.Configuration.Entities.Experiment;

public class GeneratedTestExecutionEntityConfiguration : IEntityTypeConfiguration<GeneratedTestExecutionEntity>
{
    public void Configure(EntityTypeBuilder<GeneratedTestExecutionEntity> builder)
    {
        builder.ToTable("generated_test_executions");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.GenerationAttemptId).HasColumnName("generation_attempt_id").IsRequired();
        builder.Property(x => x.TestRunId).HasColumnName("test_run_id");
        builder.Property(x => x.BaselineTestRunId).HasColumnName("baseline_test_run_id");
        builder.Property(x => x.MemberId).HasColumnName("member_id");
        builder.Property(x => x.GeneratedTestCode).HasColumnName("generated_test_code");
        builder.Property(x => x.GeneratedTestMethodName).HasColumnName("generated_test_method_name");
        builder.Property(x => x.CompilationSucceeded).HasColumnName("compilation_succeeded").IsRequired();
        builder.Property(x => x.CompilationErrors).HasColumnName("compilation_errors");
        builder.Property(x => x.TestPassed).HasColumnName("test_passed").IsRequired();
        builder.Property(x => x.RuntimeErrors).HasColumnName("runtime_errors");
        builder.Property(x => x.AssertionErrors).HasColumnName("assertion_errors");
        builder.Property(x => x.ExecutionTimeMs).HasColumnName("execution_time_ms").IsRequired();
        builder.Property(x => x.CoverageBefore).HasColumnName("coverage_before");
        builder.Property(x => x.FinalCoverage).HasColumnName("final_coverage");
        builder.Property(x => x.CoverageDelta).HasColumnName("coverage_delta");
        builder.Property(x => x.BaselineMutationScore).HasColumnName("baseline_mutation_score");
        builder.Property(x => x.MutationScoreAfter).HasColumnName("mutation_score_after");
        builder.Property(x => x.MutationScoreDelta).HasColumnName("mutation_score_delta");
        builder.Property(x => x.TestClassification).HasColumnName("test_classification").IsRequired();
        builder.Property(x => x.StructuredErrors).HasColumnName("structured_errors");
        builder.Needs<TestRunEntity>(
            nameof(GeneratedTestExecutionEntity.TestRunId), nameof(GeneratedTestExecutionEntity.BaselineTestRunId));
        builder.Needs<MemberEntity>(nameof(GeneratedTestExecutionEntity.MemberId));
    }
}
