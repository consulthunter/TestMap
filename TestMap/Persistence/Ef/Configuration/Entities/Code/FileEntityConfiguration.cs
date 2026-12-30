using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TestMap.Models.Code;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Entities.Experiment;

namespace TestMap.Persistence.Ef.Configuration.Entities.Code;

public class FileEntityConfiguration : IEntityTypeConfiguration<FileEntity>
{
    public void Configure(EntityTypeBuilder<FileEntity> builder)
    {
        builder.ToTable("files");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.CSharpProjectId).HasColumnName("csharp_project_id").IsRequired();
        builder.Property(x => x.UsingStatements)
            .HasColumnName("using_statements")
            .HasConversion(
                v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                v => JsonSerializer.Deserialize<List<string>>(v, (JsonSerializerOptions?)null) ?? new List<string>())
            .IsRequired();
        builder.Property(x => x.FilePath).HasColumnName("file_path").IsRequired();
        builder.Property(x => x.OriginKind).HasColumnName("origin_kind").HasDefaultValue(MemberOrigin.Baseline).IsRequired();
        builder.Property(x => x.OriginAttemptId).HasColumnName("origin_attempt_id");
        builder.Needs<AttemptEntity>(nameof(FileEntity.OriginAttemptId));

        builder.HasIndex(x => x.CSharpProjectId);
        builder.BelongsTo<CSharpProjectEntity>(nameof(FileEntity.CSharpProjectId));
        builder.HasIndex(x => new { x.FilePath, x.OriginKind, x.OriginAttemptId }).IsUnique();
        // SQLite takes two empty values for different ones, so the repository's own rows need an index of their own.
        builder.HasIndex(x => x.FilePath, "IX_files_file_path_baseline")
            .IsUnique()
            .HasFilter("origin_kind = 'Baseline'");
    }
}