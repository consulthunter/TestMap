using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TestMap.Persistence.Ef.Entities.Testing;

namespace TestMap.Persistence.Ef.Configuration.Entities.Testing;

public class EnvironmentRecordEntityConfiguration : IEntityTypeConfiguration<EnvironmentRecordEntity>
{
    public void Configure(EntityTypeBuilder<EnvironmentRecordEntity> builder)
    {
        builder.ToTable("environment_records");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.Question).HasColumnName("question").IsRequired();
        builder.Property(x => x.Value).HasColumnName("value").IsRequired();
        builder.Property(x => x.Source).HasColumnName("source").IsRequired();
        builder.Property(x => x.File).HasColumnName("file").IsRequired();
        builder.Property(x => x.Line).HasColumnName("line");
        builder.Property(x => x.Reason).HasColumnName("reason").IsRequired();
        builder.Property(x => x.RulesVersion).HasColumnName("rules_version").IsRequired();


        builder.HasIndex(x => x.Question).IsUnique();
    }
}
