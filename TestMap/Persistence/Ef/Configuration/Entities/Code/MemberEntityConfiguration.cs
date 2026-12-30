using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TestMap.Models.Code;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Entities.Experiment;

namespace TestMap.Persistence.Ef.Configuration.Entities.Code;

public class MemberEntityConfiguration : IEntityTypeConfiguration<MemberEntity>
{
    public void Configure(EntityTypeBuilder<MemberEntity> builder)
    {
        builder.ToTable("members");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.ObjectEntityId).HasColumnName("object_id").IsRequired();
        builder.Property(x => x.Name).HasColumnName("name").IsRequired();
        builder.Property(x => x.Kind).HasColumnName("kind").IsRequired();
        builder.Property(x => x.Modifiers)
            .HasColumnName("modifiers")
            .HasConversion(
                v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                v => JsonSerializer.Deserialize<List<string>>(v, (JsonSerializerOptions?)null) ?? new List<string>())
            .IsRequired();
        builder.Property(x => x.Attributes)
            .HasColumnName("attributes")
            .HasConversion(
                v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                v => JsonSerializer.Deserialize<List<string>>(v, (JsonSerializerOptions?)null) ?? new List<string>())
            .IsRequired();
        builder.Property(x => x.FullString).HasColumnName("full_string");
        builder.Property(x => x.IsTestMember).HasColumnName("is_test_member").IsRequired();
        builder.Property(x => x.TestFramework).HasColumnName("test_framework").HasDefaultValue(string.Empty).IsRequired();
        builder.Property(x => x.TestDetection).HasColumnName("test_detection").HasDefaultValue(string.Empty).IsRequired();
        builder.Property(x => x.TestDetectionReason).HasColumnName("test_detection_reason").HasDefaultValue(string.Empty).IsRequired();
        builder.Property(x => x.IsGenerated).HasColumnName("is_generated").IsRequired();
        builder.OwnsOne(x => x.Location, location =>
        {
            location.Property(x => x.StartLineNumber)
                .HasColumnName("start_line_number")
                .IsRequired();

            location.Property(x => x.BodyStartPosition)
                .HasColumnName("body_start_position")
                .IsRequired();

            location.Property(x => x.EndLineNumber)
                .HasColumnName("end_line_number")
                .IsRequired();

            location.Property(x => x.BodyEndPosition)
                .HasColumnName("body_end_position")
                .IsRequired();
        });
        builder.Property(x => x.ContentHash).HasColumnName("content_hash");
        builder.Property(x => x.Signature).HasColumnName("signature").HasDefaultValue(string.Empty).IsRequired();
        builder.Property(x => x.OriginKind).HasColumnName("origin_kind").HasDefaultValue(MemberOrigin.Baseline).IsRequired();
        builder.Property(x => x.OriginAttemptId).HasColumnName("origin_attempt_id");
        builder.Needs<AttemptEntity>(nameof(MemberEntity.OriginAttemptId));
        builder.HasIndex(x => new { x.ObjectEntityId, x.Signature, x.OriginKind, x.OriginAttemptId }).IsUnique();
        builder.HasIndex(x => x.Name);
        builder.BelongsTo<ObjectEntity>(nameof(MemberEntity.ObjectEntityId));
        // SQLite takes two empty values for different ones, so the repository's own rows need an index of their own.
        builder.HasIndex(x => new { x.ObjectEntityId, x.Signature }, "IX_members_object_id_signature_baseline")
            .IsUnique()
            .HasFilter("origin_kind = 'Baseline'");
    }
}
