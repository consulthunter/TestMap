using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using TestMap.Models.Code;
using TestMap.Persistence.Ef.Entities.AgentTools;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Entities.Coverage;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Entities.MutationTesting;
using TestMap.Persistence.Ef.Entities.Testing;

namespace TestMap.Persistence.Ef.Paths;

/// <summary>Which columns hold a path. All of them are changed by <see cref="RepositoryPaths"/>.</summary>
public static class RepositoryPathModel
{
    public static IReadOnlyList<(Type Entity, string Property)> Columns { get; } =
    [
        (typeof(CSharpSolutionEntity), nameof(CSharpSolutionEntity.FilePath)),
        (typeof(CSharpProjectEntity), nameof(CSharpProjectEntity.FilePath)),
        (typeof(FileEntity), nameof(FileEntity.FilePath)),
        // What a report or a run names, also when no row above matches it.
        (typeof(ObjectCoverageEntity), nameof(ObjectCoverageEntity.Filename)),
        (typeof(MutantEntity), nameof(MutantEntity.FilePath)),
        (typeof(MutationTestingReportEntity), nameof(MutationTestingReportEntity.ProjectRoot)),
        (typeof(CandidateCohortMemberEntity), nameof(CandidateCohortMemberEntity.SourceFilePath)),
        // The files of a run. Those that lie outside the repository keep their full path.
        (typeof(TestRunEntity), nameof(TestRunEntity.LogPath)),
        (typeof(GenerationAttemptEntity), nameof(GenerationAttemptEntity.ModifiedFilePath)),
        (typeof(ToolAttemptEntity), nameof(ToolAttemptEntity.WorkspacePath)),
        (typeof(ToolAttemptEntity), nameof(ToolAttemptEntity.ArtifactPath)),
        (typeof(ToolAttemptEntity), nameof(ToolAttemptEntity.StdOutLogPath)),
        (typeof(ToolAttemptEntity), nameof(ToolAttemptEntity.StdErrLogPath)),
        (typeof(ToolAttemptEntity), nameof(ToolAttemptEntity.JsonlLogPath))
    ];

    internal static void Apply(ModelBuilder modelBuilder, RepositoryPaths paths)
    {
        var converter = new ValueConverter<string, string>(x => paths.ToSaved(x), x => paths.ToFull(x));
        foreach (var (entity, property) in Columns)
            modelBuilder.Entity(entity).Property(property).HasConversion(converter);
        modelBuilder.Entity<CSharpProjectEntity>().Property(x => x.BuildMetadata)
            .HasConversion(x => Write(x, paths), x => Read(x, paths));
    }

    private static string Write(ProjectBuildMetadataModel metadata, RepositoryPaths paths)
    {
        var json = JsonSerializer.SerializeToNode(metadata)!;
        json[nameof(metadata.GlobalJsonPath)] = paths.ToSaved(metadata.GlobalJsonPath);
        return json.ToJsonString();
    }

    private static ProjectBuildMetadataModel Read(string json, RepositoryPaths paths)
    {
        var metadata = JsonSerializer.Deserialize<ProjectBuildMetadataModel>(json) ?? new ProjectBuildMetadataModel();
        metadata.GlobalJsonPath = paths.ToFull(metadata.GlobalJsonPath);
        return metadata;
    }
}

/// <summary>EF keeps one model for each context type. Here there is one for each checkout, because the paths differ.</summary>
internal sealed class RepositoryModelCacheKeyFactory : IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime)
    {
        return (context.GetType(), (context as TestMapDbContext)?.Paths.Root, designTime);
    }
}
