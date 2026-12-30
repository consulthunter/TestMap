using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Models.Code;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Entities.Coverage;
using TestMap.Persistence.Ef.Entities.MutationTesting;
using TestMap.Services.TestGeneration.TargetSelection;
using TestMap.Services.TestGeneration.TargetSelection.Strategies;

namespace TestMap.UnitTests.TestGeneration;

public sealed class MetricDrivenCandidateSelectionStrategyTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public async Task SelectAsync_CountsUndetectedMutantsWithSqliteTranslatablePredicate()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<TestMapDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var db = new TestMapDbContext(options);
        await db.Database.EnsureCreatedAsync();
        db.MutationTestingReports.Add(new MutationTestingReportEntity
        {
            Id = 1,
            SchemaVersion = "test",
            ProjectRoot = "."
        });
        db.MutantResults.AddRange(
            Mutant(1, "Survived"),
            Mutant(2, "Killed"));
        await db.SaveChangesAsync();

        var strategy = new MetricDrivenCandidateSelectionStrategy(db);
        var selected = await strategy.SelectAsync(
            new CandidateSelectionContext
            {
                ExperimentConfiguration = new ExperimentConfig(),
                TargetSelection = new TargetSelectionConfig
                {
                    MetricDrivenImprovement = new MetricDrivenImprovementConfig
                    {
                        Metric = MetricDrivenMetric.SurvivingMutants,
                        Budget = new MetricDrivenBudgetConfig { MaxTargets = 1 }
                    }
                },
                SelectionTime = DateTime.UtcNow,
                EffectiveLimit = 1
            },
            [
                new CandidateSelectionRow(1, "SurvivingTarget", "public void SurvivingTarget() { }", 0.0, 1),
                new CandidateSelectionRow(2, "KilledTarget", "public void KilledTarget() { }", 0.0, 1)
            ]);

        Assert.Equal(2, selected.Count);
        var candidate = selected.First();
        Assert.Equal(1, candidate.MemberId);
        Assert.Contains("undetected_mutants=1", candidate.MetricSelectionReason);
    }

    /// <summary>
    /// A candidate with LineCoverage metric and uncovered lines scores higher than a
    /// fully-covered candidate, so the uncovered one appears first in the output.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task SelectAsync_LineCoverageMetric_RanksUncoveredMemberHigher()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<TestMapDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var db = new TestMapDbContext(options);
        await db.Database.EnsureCreatedAsync();

        db.MemberCoverages.AddRange(
            // Member 1: 0/10 lines covered — high expected delta
            new MemberCoverageEntity
            {
                Id = 1, MemberId = 1, CoverageReportId = 1, LineRate = 0.0,
                LinesValid = 10, LinesCovered = 0, Complexity = 1
            },
            // Member 2: 10/10 lines covered — zero expected delta
            new MemberCoverageEntity
            {
                Id = 2, MemberId = 2, CoverageReportId = 1, LineRate = 1.0,
                LinesValid = 10, LinesCovered = 10, Complexity = 1
            });
        await db.SaveChangesAsync();

        var strategy = new MetricDrivenCandidateSelectionStrategy(db);
        var selected = await strategy.SelectAsync(
            new CandidateSelectionContext
            {
                ExperimentConfiguration = new Models.Configuration.ExperimentConfig(),
                TargetSelection = new TargetSelectionConfig
                {
                    MetricDrivenImprovement = new MetricDrivenImprovementConfig
                    {
                        Metric = MetricDrivenMetric.LineCoverage
                    }
                },
                SelectionTime = DateTime.UtcNow,
                EffectiveLimit = 2
            },
            [
                new CandidateSelectionRow(1, "UncoveredMethod", "public void UncoveredMethod() { }", 0.0, 1),
                new CandidateSelectionRow(2, "CoveredMethod", "public void CoveredMethod() { }", 1.0, 1)
            ]);

        Assert.Equal(2, selected.Count);
        Assert.Equal(1, selected[0].MemberId); // uncovered method ranked first
    }

    /// <summary>
    /// A candidate whose expected metric delta is below 0.01 receives guardrail
    /// status "failed". When ExcludeFailedGuardrails is true, its final score is forced
    /// to zero and it appears last in the ordered output.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task SelectAsync_GuardrailFailed_ScoreSetToZeroAndCandidateRankedLast()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<TestMapDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var db = new TestMapDbContext(options);
        await db.Database.EnsureCreatedAsync();

        db.MutationTestingReports.Add(new MutationTestingReportEntity
        {
            Id = 1, SchemaVersion = "test", ProjectRoot = "."
        });
        // Member 1: has surviving mutants → positive delta
        db.MutantResults.Add(Mutant(1, "Survived"));
        // Member 2: no surviving mutants → delta below 0.01 → guardrail fails
        await db.SaveChangesAsync();

        var strategy = new MetricDrivenCandidateSelectionStrategy(db);
        var selected = await strategy.SelectAsync(
            new CandidateSelectionContext
            {
                ExperimentConfiguration = new Models.Configuration.ExperimentConfig(),
                TargetSelection = new TargetSelectionConfig
                {
                    MetricDrivenImprovement = new MetricDrivenImprovementConfig
                    {
                        Metric = MetricDrivenMetric.SurvivingMutants,
                        Guardrails = new MetricDrivenGuardrailsConfig
                        {
                            ExcludeFailedGuardrails = true
                        }
                    }
                },
                SelectionTime = DateTime.UtcNow,
                EffectiveLimit = 2
            },
            [
                new CandidateSelectionRow(1, "WithMutants", "public void WithMutants() { }", 0.0, 1),
                new CandidateSelectionRow(2, "WithoutMutants", "public void WithoutMutants() { }", 0.0, 1)
            ]);

        Assert.Equal(2, selected.Count);
        Assert.Equal(1, selected[0].MemberId);              // positive delta first
        Assert.Equal("failed", selected[1].MetricGuardrailStatus);
    }

    /// <summary>
    /// What an earlier experiment left behind must not change what the next one chooses: its attempts, its baselines for
    /// single methods, the tests that it wrote, and an older baseline of the whole repository.
    /// </summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(MetricDrivenMetric.MutationScore)]
    [InlineData(MetricDrivenMetric.SurvivingMutants)]
    [InlineData(MetricDrivenMetric.LineCoverage)]
    [InlineData(MetricDrivenMetric.BranchCoverage)]
    [InlineData(MetricDrivenMetric.CoverageGaps)]
    [InlineData(MetricDrivenMetric.UncoveredPublicMethods)]
    [InlineData(MetricDrivenMetric.SourceMethodsWithNoTests)]
    [InlineData(MetricDrivenMetric.AssertionQuality)]
    public async Task SelectAsync_AfterAnotherExperiment_ScoresLikeOnAFreshDatabase(MetricDrivenMetric metric)
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = new TestMapDbContext(
            new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        // Method 3 is outside the pool, and counts in the totals.
        for (var member = 1; member <= 3; member++)
        {
            db.Members.Add(new MemberEntity { Id = member, Name = $"M{member}", Signature = $"M{member}", ContentHash = $"m{member}" });
            db.Mutants.Add(new MutantEntity { Id = member, MemberId = member, ContentHash = $"a{member}" });
            db.Mutants.Add(new MutantEntity { Id = member + 10, MemberId = member, ContentHash = $"b{member}" });
        }

        db.Members.Add(new MemberEntity { Id = 20, Name = "Test", Signature = "Test", IsTestMember = true, ContentHash = "t" });
        db.Invocations.Add(new InvocationEntity { MemberId = 20, InvokedMemberId = 2, ContentHash = "call" });
        await AddMeasurementAsync(db, 5, TestReportRole.RepositoryBaseline, ["Survived", "Killed"], covered: 2, gaps: 3);
        await AddMeasurementAsync(db, 6, TestReportRole.RepositoryBaseline, ["NoCoverage", "Killed"], covered: 4, gaps: 2, only: 2);
        var fresh = await ScoreAsync();

        // Ids tell which is newer. The old baseline is older, all others are newer.
        await AddMeasurementAsync(db, 1, TestReportRole.RepositoryBaseline, ["Survived", "Survived"], covered: 0, gaps: 9);
        await AddMeasurementAsync(db, 7, TestReportRole.TargetedBaseline, ["Survived", "Survived"], covered: 1, gaps: 7, only: 1);
        await AddMeasurementAsync(db, 8, TestReportRole.AttemptMeasurement, ["Killed", "Killed"], covered: 10, gaps: 1, only: 2);
        db.Members.Add(new MemberEntity
        {
            Id = 21, Name = "Agent", Signature = "Agent", IsTestMember = true, ContentHash = "x",
            OriginKind = MemberOrigin.ToolAttempt, OriginAttemptId = 1
        });
        db.Invocations.Add(new InvocationEntity { MemberId = 21, InvokedMemberId = 1, ContentHash = "call2" });
        await db.SaveChangesAsync();

        Assert.Equal(fresh, await ScoreAsync());

        async Task<List<(int, double?, double?, string)>> ScoreAsync()
        {
            var selected = await new MetricDrivenCandidateSelectionStrategy(db).SelectAsync(
                new CandidateSelectionContext
                {
                    ExperimentConfiguration = new ExperimentConfig(),
                    TargetSelection = new TargetSelectionConfig
                        { MetricDrivenImprovement = new MetricDrivenImprovementConfig { Metric = metric } },
                    SelectionTime = DateTime.UtcNow,
                    EffectiveLimit = 2
                },
                [
                    new CandidateSelectionRow(1, "M1", "public void M1() { }", 0.0, 1),
                    new CandidateSelectionRow(2, "M2", "public void M2() { }", 0.4, 1)
                ]);
            return selected
                .Select(x => (x.MemberId, x.MetricDrivenScore, x.ExpectedMetricDelta, x.MetricSelectionReason))
                .ToList();
        }
    }

    private static async Task AddMeasurementAsync(
        TestMapDbContext db, int id, string role, string[] mutants, int covered, int gaps, int? only = null)
    {
        db.CoverageReports.Add(new CoverageReportEntity
        {
            Id = id, ReportRole = role, HasUsableCoverage = true, MeasurementPolicyVersion = "coverage-integrity-v1"
        });
        db.MutationTestingReports.Add(new MutationTestingReportEntity { Id = id, TestRunId = id, ReportRole = role });
        for (var member = 1; member <= 3; member++)
        {
            if (only.HasValue && only != member) continue;
            var coverage = new MemberCoverageEntity
            {
                CoverageReportId = id, MemberId = member, AttributionStatus = "Mapped", LineRate = covered / 10.0,
                LinesValid = 10, LinesCovered = covered, BranchesValid = 10, BranchesCovered = covered
            };
            db.CoverageGaps.AddRange(Enumerable.Range(1, gaps).Select(line => new CoverageGapEntity
                { MemberCoverage = coverage, LineNumber = line, GapKind = "UncoveredLine" }));
            db.MutantResults.AddRange(
                new MutantResultEntity
                    { MutationTestingReportId = id, MutantId = member, StrykerMutantId = "1", Status = mutants[0] },
                new MutantResultEntity
                    { MutationTestingReportId = id, MutantId = member + 10, StrykerMutantId = "2", Status = mutants[1] });
        }

        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Weight validation throws when any individual weight falls outside [0.01, 0.99].
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task SelectAsync_InvalidWeightOutOfRange_ThrowsInvalidOperationException()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<TestMapDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var db = new TestMapDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var strategy = new MetricDrivenCandidateSelectionStrategy(db);
        var badConfig = new MetricDrivenImprovementConfig
        {
            Metric = MetricDrivenMetric.SurvivingMutants,
            Weights = new MetricDrivenWeightsConfig
            {
                ExpectedMetricDelta = 0.0,  // below minimum 0.01
                Confidence = 0.25,
                Feasibility = 0.25,
                InverseCost = 0.25,
                Guardrail = 0.25
            }
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            strategy.SelectAsync(
                new CandidateSelectionContext
                {
                    ExperimentConfiguration = new Models.Configuration.ExperimentConfig(),
                    TargetSelection = new TargetSelectionConfig { MetricDrivenImprovement = badConfig },
                    SelectionTime = DateTime.UtcNow,
                    EffectiveLimit = 1
                },
                [new CandidateSelectionRow(1, "M", "public void M() { }", 0.0, 1)]));
    }

    /// <summary>
    /// Weight validation throws when the weights do not sum to 1.0 (within tolerance).
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task SelectAsync_WeightsNotSummingToOne_ThrowsInvalidOperationException()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<TestMapDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var db = new TestMapDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var strategy = new MetricDrivenCandidateSelectionStrategy(db);
        var badConfig = new MetricDrivenImprovementConfig
        {
            Metric = MetricDrivenMetric.SurvivingMutants,
            Weights = new MetricDrivenWeightsConfig
            {
                ExpectedMetricDelta = 0.5,  // sum = 0.5+0.2+0.2+0.2+0.2 = 1.3 ≠ 1.0
                Confidence = 0.2,
                Feasibility = 0.2,
                InverseCost = 0.2,
                Guardrail = 0.2
            }
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            strategy.SelectAsync(
                new CandidateSelectionContext
                {
                    ExperimentConfiguration = new Models.Configuration.ExperimentConfig(),
                    TargetSelection = new TargetSelectionConfig { MetricDrivenImprovement = badConfig },
                    SelectionTime = DateTime.UtcNow,
                    EffectiveLimit = 1
                },
                [new CandidateSelectionRow(1, "M", "public void M() { }", 0.0, 1)]));
    }

    /// <summary>
    /// When the candidate pool is empty, SelectAsync returns an empty list without
    /// performing any database queries that could throw.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task SelectAsync_EmptyPool_ReturnsEmptyList()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<TestMapDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var db = new TestMapDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var strategy = new MetricDrivenCandidateSelectionStrategy(db);
        var selected = await strategy.SelectAsync(
            new CandidateSelectionContext
            {
                ExperimentConfiguration = new Models.Configuration.ExperimentConfig(),
                TargetSelection = new TargetSelectionConfig
                {
                    MetricDrivenImprovement = new MetricDrivenImprovementConfig
                        { Metric = MetricDrivenMetric.SurvivingMutants }
                },
                SelectionTime = DateTime.UtcNow,
                EffectiveLimit = 10
            },
            []);

        Assert.Empty(selected);
    }

    private static MutantResultEntity Mutant(int memberId, string status)
    {
        return new MutantResultEntity
        {
            MutationTestingReportId = 1,
            StrykerMutantId = $"M{memberId}",
            Status = status,
            Mutant = new MutantEntity { MemberId = memberId, ContentHash = $"hash-m{memberId}" }
        };
    }
}
