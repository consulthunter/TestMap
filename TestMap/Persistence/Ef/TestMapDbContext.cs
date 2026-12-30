using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TestMap.Persistence.Ef.Configuration;
using TestMap.Persistence.Ef.Entities;
using TestMap.Persistence.Ef.Entities.AgentTools;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Entities.Coverage;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Entities.MutationTesting;
using TestMap.Persistence.Ef.Entities.Testing;
using TestMap.Persistence.Ef.Paths;

namespace TestMap.Persistence.Ef;

public class TestMapDbContext : DbContext
{
    public TestMapDbContext(DbContextOptions<TestMapDbContext> options)
        : this(options, new RepositoryPaths(null))
    {
    }

    /// <param name="paths">Changes the paths of the code into the ones of the database.</param>
    public TestMapDbContext(DbContextOptions<TestMapDbContext> options, RepositoryPaths paths)
        : base(options)
    {
        Paths = paths;
    }

    public RepositoryPaths Paths { get; }

    public DbSet<ProjectEntity> Projects => Set<ProjectEntity>();
    public DbSet<CodeMetricEntity> CodeMetrics => Set<CodeMetricEntity>();
    public DbSet<CSharpProjectEntity> CSharpProjects => Set<CSharpProjectEntity>();
    public DbSet<SolutionProjectEntity> SolutionProjects => Set<SolutionProjectEntity>();
    public DbSet<ProjectReferenceEntity> ProjectReferences => Set<ProjectReferenceEntity>();
    public DbSet<CSharpSolutionEntity> CSharpSolutions => Set<CSharpSolutionEntity>();
    public DbSet<FileEntity> Files => Set<FileEntity>();
    public DbSet<InvocationEntity> Invocations => Set<InvocationEntity>();
    public DbSet<MemberEntity> Members => Set<MemberEntity>();
    public DbSet<ObjectEntity> Objects => Set<ObjectEntity>();
    public DbSet<CoverageReportEntity> CoverageReports => Set<CoverageReportEntity>();
    public DbSet<CoverageGapEntity> CoverageGaps => Set<CoverageGapEntity>();
    public DbSet<MemberCoverageEntity> MemberCoverages => Set<MemberCoverageEntity>();
    public DbSet<ObjectCoverageEntity> ObjectCoverages => Set<ObjectCoverageEntity>();
    public DbSet<MutationTestingReportEntity> MutationTestingReports => Set<MutationTestingReportEntity>();
    public DbSet<MutantEntity> Mutants => Set<MutantEntity>();
    public DbSet<MutantResultEntity> MutantResults => Set<MutantResultEntity>();
    public DbSet<MutantTestEntity> MutantTests => Set<MutantTestEntity>();
    public DbSet<TestResultEntity> TestResults => Set<TestResultEntity>();
    public DbSet<TestRunEntity> TestRuns => Set<TestRunEntity>();
    public DbSet<TestDetectionDifferenceEntity> TestDetectionDifferences => Set<TestDetectionDifferenceEntity>();
    public DbSet<TestSmellEntity> TestSmells => Set<TestSmellEntity>();
    public DbSet<TestAssertionStrengthEntity> TestAssertionStrengths => Set<TestAssertionStrengthEntity>();
    public DbSet<ExperimentRunEntity> ExperimentRuns => Set<ExperimentRunEntity>();
    public DbSet<CandidateCohortEntity> CandidateCohorts => Set<CandidateCohortEntity>();
    public DbSet<CandidateCohortMemberEntity> CandidateCohortMembers => Set<CandidateCohortMemberEntity>();
    public DbSet<ExperimentMatrixWorkItemEntity> ExperimentMatrixWorkItems => Set<ExperimentMatrixWorkItemEntity>();
    public DbSet<CandidateInventoryEntity> CandidateInventory => Set<CandidateInventoryEntity>();
    public DbSet<SourceTestMappingEntity> SourceTestMappings => Set<SourceTestMappingEntity>();
    public DbSet<SourceTestMappingTraceStepEntity> SourceTestMappingTraceSteps => Set<SourceTestMappingTraceStepEntity>();
    public DbSet<CandidateMethodEntity> CandidateMethods => Set<CandidateMethodEntity>();
    public DbSet<GenerationAttemptEntity> GenerationAttempts => Set<GenerationAttemptEntity>();
    public DbSet<GenerationStepEntity> GenerationSteps => Set<GenerationStepEntity>();
    public DbSet<GeneratedTestExecutionEntity> TestExecutions => Set<GeneratedTestExecutionEntity>();
    public DbSet<EnvironmentRecordEntity> EnvironmentRecords => Set<EnvironmentRecordEntity>();
    public DbSet<ToolAttemptEntity> ToolAttempts => Set<ToolAttemptEntity>();
    public DbSet<ToolAttemptGeneratedTestEntity> ToolAttemptGeneratedTests => Set<ToolAttemptGeneratedTestEntity>();
    public DbSet<CandidateBaselineEntity> CandidateBaselines => Set<CandidateBaselineEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(TestMapDbContext).Assembly);
        RepositoryPathModel.Apply(modelBuilder, Paths);
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        optionsBuilder.ReplaceService<IModelCacheKeyFactory, RepositoryModelCacheKeyFactory>();
        optionsBuilder.ReplaceService<IMigrationsSqlGenerator, LayoutSqlGenerator>();
    }
}
