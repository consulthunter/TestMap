using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TestMap.Persistence.Ef.Entities.Testing;

namespace TestMap.Persistence.Ef.Configuration.Entities.Testing;

public class TestAssertionStrengthEntityConfiguration : IEntityTypeConfiguration<TestAssertionStrengthEntity>
{
    public void Configure(EntityTypeBuilder<TestAssertionStrengthEntity> builder)
    {
        builder.ToTable("test_assertion_strengths", table => table.HasCheckConstraint(
            "CK_test_assertion_strengths_one_test",
            "(member_id IS NULL) <> (generated_test_execution_id IS NULL)"));

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.MemberId).HasColumnName("member_id");
        builder.Property(x => x.GeneratedTestExecutionId).HasColumnName("generated_test_execution_id");
        builder.Property(x => x.AssertionCount).HasColumnName("assertion_count").IsRequired();
        builder.Property(x => x.AssertionStrength).HasColumnName("assertion_strength").IsRequired();
        builder.Property(x => x.ExistenceCount).HasColumnName("existence_count").IsRequired();
        builder.Property(x => x.BooleanCount).HasColumnName("boolean_count").IsRequired();
        builder.Property(x => x.ValueCount).HasColumnName("value_count").IsRequired();
        builder.Property(x => x.ErrorCount).HasColumnName("error_count").IsRequired();
        builder.Property(x => x.ContainmentCount).HasColumnName("containment_count").IsRequired();
        builder.Property(x => x.TypeCount).HasColumnName("type_count").IsRequired();
        builder.Property(x => x.MockCount).HasColumnName("mock_count").IsRequired();
        builder.Property(x => x.SnapshotCount).HasColumnName("snapshot_count").IsRequired();
        builder.Property(x => x.UnknownCount).HasColumnName("unknown_count").IsRequired();
        builder.Property(x => x.AlwaysTrueCount).HasColumnName("always_true_count").IsRequired();
        builder.Property(x => x.HelperCount).HasColumnName("helper_count").IsRequired();
        builder.Property(x => x.Basis).HasColumnName("basis").IsRequired();
        builder.Property(x => x.StrengthRules).HasColumnName("strength_rules").IsRequired();

        builder.HasOne(x => x.Member)
            .WithMany()
            .HasForeignKey(x => x.MemberId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.GeneratedTestExecution)
            .WithMany()
            .HasForeignKey(x => x.GeneratedTestExecutionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => x.MemberId).IsUnique();
        builder.HasIndex(x => x.GeneratedTestExecutionId).IsUnique();
    }
}
