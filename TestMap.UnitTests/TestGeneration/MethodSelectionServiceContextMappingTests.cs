using Microsoft.Data.Sqlite;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Serilog;
using Serilog.Core;
using TestMap.App;
using TestMap.Models;
using TestMap.Models.Code;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Entities.Coverage;
using TestMap.Models.Configuration.Experiment;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Entities.MutationTesting;
using TestMap.Persistence.Ef.Entities.Testing;
using TestMap.Models.Experiment;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef.Repositories.Experiment;
using TestMap.Services.StaticAnalysis;
using TestMap.Services.Tasks;
using TestMap.Services.TestGeneration.TargetSelection;
using TestMap.Services.TestGeneration.TargetSelection.Strategies;
using Location = TestMap.Models.Code.Location;
using TestMap.UnitTests.Persistence;

namespace TestMap.UnitTests.TestGeneration;

public sealed class MethodSelectionServiceContextMappingTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public async Task GetMethodContextAsync_MapsDirectlyInvokingTest()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedProjectAsync(db, includeDirectInvocation: true);
        var service = await CreateServiceAsync(db);

        var context = await service.GetMethodContextAsync(10);

        Assert.NotNull(context);
        Assert.Equal(20, context.Method.ExistingTestMemberId);
        Assert.Equal("Target_InvokesProductionMethod", context.Method.ExistingTestMethodName);
        Assert.Contains("Context mapping: Direct", context.Method.TestStateReason);
        Assert.Contains("Trace of a test.", context.Method.TestStateReason);
    }

    /// <summary>
    /// The example test decides, then its class, then the only framework of its project. TestMap used to take NUnit when it
    /// knew none, and then asked for a test that couldn't compile.
    /// </summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("MSTest", "xUnit", "NUnit", "MSTest", "using Microsoft.VisualStudio.TestTools.UnitTesting;")]
    [InlineData("", "xUnit", "NUnit", "xUnit", "using Xunit;")]
    [InlineData("", "", "TUnit", "TUnit", "using TUnit.Core;")]
    [InlineData("", "", "NUnit,TUnit", "", null)]
    [InlineData("", "", "", "", null)]
    public async Task GetMethodContextAsync_TestFramework_IsNeverGuessed(
        string ofTest, string ofClass, string ofProject, string expected, string? expectedUsing)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedProjectAsync(db, includeDirectInvocation: true);
        (await db.Members.SingleAsync(x => x.Id == 20)).TestFramework = ofTest;
        (await db.Objects.SingleAsync(x => x.Id == 2)).TestFramework = ofClass;
        (await db.Files.SingleAsync(x => x.Id == 2)).UsingStatements = [];
        var project = await db.CSharpProjects.SingleAsync(x => x.Id == 2);
        project.BuildMetadata = new ProjectBuildMetadataModel
        {
            IsTestProject = true,
            TestFrameworks = [.. ofProject.Split(',', StringSplitOptions.RemoveEmptyEntries)]
        };
        await db.SaveChangesAsync();

        var context = await (await CreateServiceAsync(db)).GetMethodContextAsync(10);

        Assert.Equal(expected, context!.TestFramework);
        if (expectedUsing == null) Assert.Equal("using System;", context.TestDependencies);
        else Assert.StartsWith(expectedUsing, context.TestDependencies);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task GetMethodContextAsync_TestThatNeverCallsTheMethod_IsNoExample()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedProjectAsync(db, includeDirectInvocation: false);
        var service = await CreateServiceAsync(db);

        var context = await service.GetMethodContextAsync(10);

        Assert.NotNull(context);
        Assert.Null(context.Method.ExistingTestMemberId);
        Assert.Null(context.Method.ExistingTestMethodName);
        Assert.Contains("Context mapping: no test context selected.", context.Method.TestStateReason);
        Assert.Equal("TargetServiceTests", context.TestClassName);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task GetMethodContextAsync_WhenCoverageIsMissing_RecordsEvidenceUnavailable()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedProjectAsync(db, includeDirectInvocation: false);
        var service = await CreateServiceAsync(db);

        var context = await service.GetMethodContextAsync(10);

        Assert.NotNull(context);
        Assert.NotNull(context.Testability);
        Assert.Contains(TestEvidenceStatus.EvidenceUnavailable, context.Testability.EvidenceStatuses);
        Assert.DoesNotContain(TestEvidenceStatus.ObservedUntested, context.Testability.EvidenceStatuses);
        Assert.Contains("EvidenceUnavailable", context.AccessPathSummary);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task GetMethodContextAsync_DirectPrivateInvocation_DoesNotUseReflectionFallback()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedProjectAsync(db, includeDirectInvocation: true);
        var target = await db.Members.SingleAsync(x => x.Id == 10);
        target.FullString = "private int Target() => 1;";
        target.Modifiers = ["private"];
        await db.SaveChangesAsync();
        var service = await CreateServiceAsync(db);

        var context = await service.GetMethodContextAsync(10);

        Assert.NotNull(context);
        Assert.NotNull(context.Testability);
        Assert.Equal(MemberVisibility.Private, context.Testability.Visibility);
        var accessPath = Assert.Single(context.Testability.AccessPaths);
        Assert.Equal(TestAccessStrategy.NotReasonablyTestable, accessPath.Strategy);
        Assert.False(accessPath.IsLegalFromTest);
        Assert.False(accessPath.RequiresReflection);
        Assert.NotEqual(TestAccessStrategy.ReflectionFallback, accessPath.Strategy);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task GetMethodContextAsync_MapsIndirectlyInvokingTest()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedProjectAsync(db, includeDirectInvocation: false);
        await SeedIndirectInvocationAsync(db);
        var service = await CreateServiceAsync(db);

        var context = await service.GetMethodContextAsync(10);

        Assert.NotNull(context);
        Assert.Equal(20, context.Method.ExistingTestMemberId);
        Assert.Equal("Target_InvokesProductionMethod", context.Method.ExistingTestMethodName);
        Assert.Equal("Indirect", context.ContextEvidenceKind);
        Assert.Contains("invokes entrypoint 'PublicTarget'", context.ContextEvidenceSummary);
        Assert.Contains("Context mapping: Indirect", context.Method.TestStateReason);
        Assert.NotNull(context.Testability);
        Assert.Equal(MemberVisibility.Private, context.Testability.Visibility);
        var accessPath = Assert.Single(context.Testability.AccessPaths);
        Assert.Equal(TestAccessStrategy.PublicCallerPath, accessPath.Strategy);
        Assert.Equal([12, 10], accessPath.PathMemberIds);
        Assert.True(accessPath.IsLegalFromTest);
        Assert.False(accessPath.RequiresReflection);
        Assert.Contains("strategy=PublicCallerPath", context.AccessPathSummary);
        Assert.Contains("path=12 -> 10", context.AccessPathSummary);
        Assert.Contains("Mapped example test: Target_InvokesProductionMethod.", context.AccessPathSummary);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task GetMethodContextAsync_ConfiguredIndirectDepthZero_DoesNotMapIndirectInvocation()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedProjectAsync(db, includeDirectInvocation: false);
        await SeedIndirectInvocationAsync(db);
        var service = await CreateServiceAsync(db, maxIndirectInvocationDepth: 0);

        var context = await service.GetMethodContextAsync(10);

        Assert.NotNull(context);
        Assert.Null(context.Method.ExistingTestMemberId);
        Assert.Equal("None", context.ContextEvidenceKind);
        Assert.Contains("Context mapping: no test context selected.", context.Method.TestStateReason);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task GetMethodContextAsync_IndirectInvocation_AllowsCrossProductionProjectEntrypoint()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedProjectAsync(db, includeDirectInvocation: false);
        await SeedCrossProductionProjectEntrypointAsync(db);
        var service = await CreateServiceAsync(db);

        var context = await service.GetMethodContextAsync(10);

        Assert.NotNull(context);
        Assert.Equal(20, context.Method.ExistingTestMemberId);
        Assert.Equal("Indirect", context.ContextEvidenceKind);
        Assert.Contains("invokes entrypoint 'ApiEntrypoint'", context.ContextEvidenceSummary);
        var accessPath = Assert.Single(context.Testability!.AccessPaths);
        Assert.Equal([40, 10], accessPath.PathMemberIds);
        Assert.Equal(40, accessPath.EntrypointMemberId);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task GetMethodContextAsync_ConfiguredIndirectDepthTwo_MapsTwoProductionHops()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedProjectAsync(db, includeDirectInvocation: false);
        await SeedTwoHopIndirectInvocationAsync(db);
        var service = await CreateServiceAsync(db, maxIndirectInvocationDepth: 2);

        var context = await service.GetMethodContextAsync(10);

        Assert.NotNull(context);
        Assert.Equal("Indirect", context.ContextEvidenceKind);
        var accessPath = Assert.Single(context.Testability!.AccessPaths);
        Assert.Equal([13, 12, 10], accessPath.PathMemberIds);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task GetMethodContextAsync_MapsHelperMediatedPath()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedProjectAsync(db, includeDirectInvocation: false);
        await SeedHelperMediatedInvocationAsync(db);
        var service = await CreateServiceAsync(db);

        var context = await service.GetMethodContextAsync(10);

        Assert.NotNull(context);
        Assert.Equal(20, context.Method.ExistingTestMemberId);
        Assert.Equal("Target_InvokesProductionMethod", context.Method.ExistingTestMethodName);
        Assert.Equal("Indirect", context.ContextEvidenceKind);
        Assert.Contains("invokes entrypoint 'PublicTarget'", context.ContextEvidenceSummary);
        Assert.NotNull(context.Testability);
        Assert.Equal(MemberVisibility.Private, context.Testability.Visibility);
        var accessPath = Assert.Single(context.Testability.AccessPaths);
        Assert.Equal(TestAccessStrategy.HelperMediatedPath, accessPath.Strategy);
        Assert.Equal([30, 12, 10], accessPath.PathMemberIds);
        Assert.True(accessPath.IsLegalFromTest);
        Assert.Contains("strategy=HelperMediatedPath", context.AccessPathSummary);
        Assert.Contains("path=30 -> 12 -> 10", context.AccessPathSummary);
        Assert.NotEmpty(context.Testability.SetupBindings);
        Assert.Contains(context.Testability.SetupBindings, x =>
            x.BindingExpression?.Contains("CreateTargetResult", StringComparison.Ordinal) == true);
        Assert.Contains(context.Testability.SetupBindings, x =>
            x.BindingKind == "Field" &&
            x.RequiredType == "TargetService" &&
            x.SourceMemberId == 31);
        Assert.Contains(context.Testability.SetupBindings, x =>
            x.BindingKind == "Property" &&
            x.RequiredType == "TargetService" &&
            x.SourceMemberId == 32);
        Assert.Contains(context.Testability.SetupBindings, x =>
            x.BindingKind == "SetupMethod" &&
            x.NeedKind == "LifecycleSetup" &&
            x.SourceMemberId == 33);
        Assert.Contains(context.Testability.SetupBindings, x =>
            x.BindingKind == "Constructor" &&
            x.NeedKind == "FixtureConstruction" &&
            x.SourceMemberId == 34);
        Assert.Contains(context.Testability.SetupBindings, x =>
            x.BindingKind == "Builder" &&
            x.RequiredType == "TargetService" &&
            x.IsPreferred);
        Assert.Contains(context.Testability.SetupBindings, x =>
            x.BindingKind == "Factory" &&
            x.RequiredType == "TargetService" &&
            x.IsPreferred);
        Assert.Contains(context.Testability.SetupBindings, x =>
            x.BindingKind == "CompatibleReturn" &&
            x.RequiredType == "TargetService" &&
            x.IsPreferred);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task SelectCandidateMethodsAsync_PersistsAllCandidatesAndTakesTheOneWithATestFirst()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedSelectionProjectAsync(db);
        await RefreshSourceTestMappingsAsync(db);
        var service = await CreateServiceAsync(db);

        var selected = await service.SelectCandidateMethodsAsync(new ExperimentConfig
        {
            CandidateLimit = 1,
            MaxCoverageThreshold = 1.0,
            // The order by kind of link applies only when selection is not randomized.
            CandidateCohort = new CandidateCohortConfig { Randomize = false }
        });

        var candidate = Assert.Single(selected);
        Assert.Equal(11, candidate.MemberId);
        Assert.Equal(21, candidate.ExistingTestMemberId);
        Assert.Equal(2, await db.CandidateInventory.CountAsync());

        var inventoryItem = await db.CandidateInventory.SingleAsync(x => x.SourceMemberId == 11);
        Assert.Equal("Direct", inventoryItem.ContextEvidenceKind);
        Assert.Equal("DirectPublicCall", inventoryItem.AccessPathStrategy);
        Assert.Equal([11], ReadAccessPath(inventoryItem));
        Assert.NotNull(inventoryItem.SourceTestMappingId);
        using var trace = JsonDocument.Parse(inventoryItem.TraceJson);
        Assert.Equal("Direct", trace.RootElement.GetProperty("EvidenceKind").GetString());
        Assert.Equal(21, trace.RootElement.GetProperty("TestMemberId").GetInt32());
        Assert.Equal("DirectTarget_InvokesProductionMethod", trace.RootElement.GetProperty("TestMethodName").GetString());
        var traceStep = await db.SourceTestMappingTraceSteps.SingleAsync(x =>
            x.SourceTestMappingId == inventoryItem.SourceTestMappingId);
        Assert.Equal(0, traceStep.StepIndex);
        Assert.Equal(21, traceStep.FromMemberId);
        Assert.Equal(11, traceStep.ToMemberId);
    }

    /// <summary>
    /// Selection is randomized by default, and a resumed run (or the other lane) re-runs
    /// selection, so the default seed must draw the same candidates every time.
    /// </summary>
    /// <summary>
    /// The kind of link decides first, then the steps, then how much of the method the test ran. Every other test here
    /// would come first by its id, so each case shows one rule.
    /// </summary>
    [Theory]
    [Trait("Category", "Unit")]
    // A test that may call the method isn't shown while a better one exists, however little is known about that one.
    [InlineData(LinkKind.Possible, 1, 1.0, LinkKind.Helper, 3, null, "Helper")]
    [InlineData(LinkKind.Possible, 1, 1.0, LinkKind.Direct, 1, 0.0, "Direct")]
    [InlineData(LinkKind.Helper, 2, 1.0, LinkKind.Direct, 1, 0.1, "Direct")]
    [InlineData(LinkKind.Helper, 3, 1.0, LinkKind.Helper, 2, 0.1, "Helper")]
    [InlineData(LinkKind.Direct, 1, 0.4, LinkKind.Direct, 1, 0.5, "Direct")]
    [InlineData(LinkKind.Direct, 1, 0.0, LinkKind.Direct, 1, null, "Direct")]
    [InlineData(LinkKind.Possible, 1, 0.5, LinkKind.Possible, 1, 0.6, "Possible")]
    public async Task GetMethodContextAsync_TakesTheBestExample(
        LinkKind firstKind, int firstSteps, double? firstReached, LinkKind bestKind, int bestSteps, double? bestReached,
        string expected)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedProjectAsync(db, includeDirectInvocation: false);
        var service = await CreateServiceAsync(db);
        AddTest(db, 40, "a", firstKind, firstSteps, firstReached);
        AddTest(db, 41, "b", bestKind, bestSteps, bestReached);
        await db.SaveChangesAsync();

        var context = await service.GetMethodContextAsync(10);

        Assert.Equal(41, context!.Method.ExistingTestMemberId);
        Assert.Equal(expected, context.ContextEvidenceKind);
    }

    /// <summary>
    /// A test of another method that surely calls this one comes before a test that may call this one. When that call is
    /// itself only possible, it doesn't.
    /// </summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(LinkKind.Direct, 41, "Indirect")]
    [InlineData(LinkKind.Possible, 40, "Possible")]
    public async Task GetMethodContextAsync_ThroughAnotherMethod_CountsHowSureTheCallIs(
        LinkKind call, int expectedTest, string expected)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedProjectAsync(db, includeDirectInvocation: false);
        await SeedIndirectInvocationAsync(db);
        db.Invocations.Remove(await db.Invocations.SingleAsync(x => x.MemberId == 20));
        (await db.Invocations.SingleAsync(x => x.MemberId == 12)).LinkKind = call;
        await db.SaveChangesAsync();
        var service = await CreateServiceAsync(db);
        AddTest(db, 40, "a", LinkKind.Possible, 1, null);
        AddTest(db, 41, "b", LinkKind.Direct, 1, null, calls: 12);
        await db.SaveChangesAsync();

        var context = await service.GetMethodContextAsync(10);

        Assert.Equal(expectedTest, context!.Method.ExistingTestMemberId);
        Assert.Equal(expected, context.ContextEvidenceKind);
    }

    private static void AddTest(
        TestMapDbContext db, int id, string signature, LinkKind kind, int steps, double? reached, int calls = 10)
    {
        db.Members.Add(new MemberEntity
        {
            Id = id,
            ObjectEntityId = 2,
            Name = $"Test{id}",
            Signature = signature,
            Kind = "method",
            IsTestMember = true,
            FullString = $"[Fact] public void Test{id}() {{ }}",
            Location = new Location(id, 1, id, 1),
            ContentHash = $"test-{id}"
        });
        db.SourceTestMappings.Add(new SourceTestMappingEntity
        {
            SourceMemberId = calls,
            TestMemberId = id,
            LinkKind = kind,
            PathLength = steps,
            MutantsReached = reached,
            StrykerAgrees = reached > 0,
            ResolverVersion = "test",
            CreatedAt = DateTime.UtcNow
        });
    }

    /// <summary>
    /// Two overloads of one test are alike in everything the choice looks at. The first by the compiler's id is taken,
    /// whichever was saved first.
    /// </summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("Direct", 10)]
    [InlineData("Indirect", 12)]
    [InlineData("Helper", 30)]
    public async Task GetMethodContextAsync_BetweenEqualTests_TakesTheFirstById(string route, int called)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedProjectAsync(db, route == "Direct");
        if (route == "Indirect") await SeedIndirectInvocationAsync(db);
        if (route == "Helper")
        {
            await SeedHelperMediatedInvocationAsync(db);
            // The helper calls the method itself, not the one in between.
            (await db.Invocations.SingleAsync(x => x.MemberId == 30)).InvokedMemberId = 10;
        }
        db.Members.Add(new MemberEntity
        {
            Id = 19,
            ObjectEntityId = 2,
            Name = "Target_InvokesProductionMethod",
            Signature = "overload",
            Kind = "method",
            IsTestMember = true,
            FullString = "[Theory] public void Target_InvokesProductionMethod(int value) { }",
            Location = new Location(1, 1, 1, 1),
            ContentHash = "overload"
        });
        db.Invocations.Add(new InvocationEntity
        {
            Id = 100,
            MemberId = 19,
            InvokedMemberId = called,
            FullString = "Overload()",
            ContentHash = "overload-invocation"
        });
        await db.SaveChangesAsync();

        var context = await (await CreateServiceAsync(db)).GetMethodContextAsync(10);

        Assert.Equal(route, context!.ContextEvidenceKind);
        Assert.Equal(20, context.Method.ExistingTestMemberId);
    }

    /// <summary>All methods of one selection share the calls that were loaded for the first of them.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task SelectCandidateMethodsAsync_LoadsAllCallsOnce()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await SeedSelectionProjectAsync(await CreateDatabaseAsync(connection));
        var recorder = new CommandRecorder();
        await using var db = new TestMapDbContext(
            new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).AddInterceptors(recorder).Options);

        var selected = await (await CreateServiceAsync(db))
            .SelectCandidateMethodsAsync(new ExperimentConfig { CandidateLimit = 5, MaxCoverageThreshold = 1.0 });

        Assert.Equal(2, selected.Count);
        Assert.Single(recorder.Commands, x =>
            x.StartsWith("SELECT \"i\".\"member_id\" AS \"Caller\"", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task SelectCandidateMethodsAsync_DefaultConfig_RandomOrderIsRepeatable()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedSelectionProjectAsync(db);
        await RefreshSourceTestMappingsAsync(db);
        var service = await CreateServiceAsync(db);

        ExperimentConfig Config() => new()
        {
            CandidateLimit = 2,
            MaxCoverageThreshold = 1.0
        };

        var first = await service.SelectCandidateMethodsAsync(Config());
        var second = await service.SelectCandidateMethodsAsync(Config());
        var all = await service.SelectCandidateMethodsAsync(new ExperimentConfig
        {
            CandidateLimit = 10,
            MaxCoverageThreshold = 1.0
        });

        Assert.Equal(first.Select(x => x.MemberId), second.Select(x => x.MemberId));
        // A limit above the eligible count takes the full eligible set.
        Assert.Equal(2, all.Count);
        Assert.Equal(first.Select(x => x.MemberId), all.Select(x => x.MemberId));
    }

    /// <summary>
    /// Attempt-time mappings persist next to the baseline ones. A mapping whose test member an
    /// attempt produced is never the example of a candidate.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task SelectCandidateMethodsAsync_IgnoresMappingsOfAttemptGeneratedTests()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedSelectionProjectAsync(db);
        await RefreshSourceTestMappingsAsync(db);
        var test = await db.Members.SingleAsync(x => x.Id == 21);
        test.OriginKind = MemberOrigin.ToolAttempt;
        test.OriginAttemptId = 5;
        await db.SaveChangesAsync();
        Assert.Contains(await db.SourceTestMappings.ToListAsync(), x => x.TestMemberId == 21);
        var service = await CreateServiceAsync(db);

        await service.SelectCandidateMethodsAsync(new ExperimentConfig
        {
            CandidateLimit = 1,
            MaxCoverageThreshold = 1.0
        });

        var inventoryItem = await db.CandidateInventory.SingleAsync(x => x.SourceMemberId == 11);
        Assert.Null(inventoryItem.SourceTestMappingId);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task SelectCandidateMethodsAsync_IncludesNonPublicMethodsWithIndirectTestContext()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedProjectAsync(db, includeDirectInvocation: false);
        await SeedIndirectInvocationAsync(db);
        await RefreshSourceTestMappingsAsync(db);
        db.CoverageReports.Add(new CoverageReportEntity
        {
            Id = 1,
            LineRate = 0.0,
            BranchRate = 0.0,
            Complexity = 1,
            Version = "test",
            Timestamp = 1,
            LinesValid = 1
        });
        db.MemberCoverages.Add(new MemberCoverageEntity
        {
            Id = 1,
            MemberId = 10,
            CoverageReportId = 1,
            LineRate = 0.0,
            LinesValid = 1,
            Complexity = 1
        });
        await db.SaveChangesAsync();
        var service = await CreateServiceAsync(db);

        var selected = await service.SelectCandidateMethodsAsync(new ExperimentConfig
        {
            CandidateLimit = 1,
            MaxCoverageThreshold = 1.0
        });

        var candidate = Assert.Single(selected);
        Assert.Equal(10, candidate.MemberId);
        Assert.Equal(20, candidate.ExistingTestMemberId);
        Assert.Equal(1, await db.CandidateInventory.CountAsync());
        var inventoryItem = await db.CandidateInventory.SingleAsync();
        Assert.Equal("Indirect", inventoryItem.ContextEvidenceKind);
        Assert.Equal([12, 10], ReadAccessPath(inventoryItem));
        Assert.NotNull(inventoryItem.SourceTestMappingId);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task SelectCandidateMethodsAsync_ExcludesTestClassHelpersFromSourceCandidates()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedProjectAsync(db, includeDirectInvocation: false);
        await SeedHelperMediatedInvocationAsync(db);
        await RefreshSourceTestMappingsAsync(db);
        db.CoverageReports.Add(new CoverageReportEntity
        {
            Id = 1,
            LineRate = 0.0,
            BranchRate = 0.0,
            Complexity = 1,
            Version = "test",
            Timestamp = 1,
            LinesValid = 2
        });
        db.MemberCoverages.AddRange(
            new MemberCoverageEntity
            {
                Id = 1,
                MemberId = 10,
                CoverageReportId = 1,
                LineRate = 0.0,
                LinesValid = 1,
                Complexity = 1
            },
            new MemberCoverageEntity
            {
                Id = 2,
                MemberId = 30,
                CoverageReportId = 1,
                LineRate = 0.0,
                LinesValid = 1,
                Complexity = 1
            });
        await db.SaveChangesAsync();
        var service = await CreateServiceAsync(db);

        var selected = await service.SelectCandidateMethodsAsync(new ExperimentConfig
        {
            CandidateLimit = 10,
            MaxCoverageThreshold = 1.0
        });

        Assert.DoesNotContain(selected, x => x.MemberId == 30);
        Assert.DoesNotContain(await db.CandidateInventory.ToListAsync(), x => x.SourceMemberId == 30);
        var candidate = Assert.Single(selected);
        Assert.Equal(10, candidate.MemberId);
        var inventoryItem = await db.CandidateInventory.SingleAsync();
        Assert.Equal("Indirect", inventoryItem.ContextEvidenceKind);
        Assert.Equal([30, 12, 10], ReadAccessPath(inventoryItem));
        // After the BFS fix, the persisted mapping stops at member 12 (first production hit via helper 30).
        Assert.NotNull(inventoryItem.SourceTestMappingId);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task SelectCandidateMethodsAsync_MethodWithoutATest_IsSavedWithoutAnExample()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedProjectAsync(db, includeDirectInvocation: false);
        db.CoverageReports.Add(new CoverageReportEntity
        {
            Id = 1,
            LineRate = 0.0,
            BranchRate = 0.0,
            Complexity = 1,
            Version = "test",
            Timestamp = 1,
            LinesValid = 1
        });
        db.MemberCoverages.Add(new MemberCoverageEntity
        {
            Id = 1,
            MemberId = 10,
            CoverageReportId = 1,
            LineRate = 0.0,
            LinesValid = 1,
            Complexity = 1
        });
        await db.SaveChangesAsync();
        var service = await CreateServiceAsync(db);

        var selected = await service.SelectCandidateMethodsAsync(new ExperimentConfig
        {
            CandidateLimit = 1,
            MaxCoverageThreshold = 1.0
        });

        var candidate = Assert.Single(selected);
        Assert.Equal(10, candidate.MemberId);
        Assert.Null(candidate.ExistingTestMemberId);
        var inventoryItem = await db.CandidateInventory.SingleAsync();
        Assert.Equal("None", inventoryItem.ContextEvidenceKind);
        using (var withoutTest = JsonDocument.Parse(inventoryItem.TraceJson))
        {
            Assert.Equal(JsonValueKind.Null, withoutTest.RootElement.GetProperty("TestMemberId").ValueKind);
            Assert.Equal(JsonValueKind.Null, withoutTest.RootElement.GetProperty("TestMethodName").ValueKind);
        }

        Assert.Null(inventoryItem.SourceTestMappingId);
        Assert.Empty(await db.SourceTestMappingTraceSteps.ToListAsync());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task SelectCandidateMethodsAsync_RequiredBaseline_ExcludesMethodsWithoutATest()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedProjectAsync(db, includeDirectInvocation: false);
        db.CoverageReports.Add(new CoverageReportEntity
        {
            Id = 1,
            LineRate = 0.0,
            BranchRate = 0.0,
            Complexity = 1,
            Version = "test",
            Timestamp = 1,
            LinesValid = 1
        });
        db.MemberCoverages.Add(new MemberCoverageEntity
        {
            Id = 1,
            MemberId = 10,
            CoverageReportId = 1,
            LineRate = 0.0,
            LinesValid = 1,
            Complexity = 1
        });
        await db.SaveChangesAsync();
        var service = await CreateServiceAsync(db);

        var selected = await service.SelectCandidateMethodsAsync(new ExperimentConfig
        {
            CandidateLimit = 1,
            MaxCoverageThreshold = 1.0
        }, onlyEligible: true);

        Assert.Empty(selected);
        var inventoryItem = await db.CandidateInventory.SingleAsync();
        Assert.False(inventoryItem.IsExperimentEligible);
        Assert.Contains("CandidateGaps.UntestedMethods", inventoryItem.IneligibilityReason);
    }

    /// <summary>
    /// The second experiment finds attempts of the first one in the database, with a newer run in which the test of the
    /// method failed. Each keeps its own selection, and both choose the same.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task SelectCandidateMethodsAsync_SecondExperiment_ChoosesTheSameAndKeepsTheFirstSelection()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedSelectionProjectAsync(db);
        db.ExperimentRuns.AddRange(new ExperimentRunEntity { Id = 1 }, new ExperimentRunEntity { Id = 2 });
        await SeedTestRunAsync(db, 1, TestReportRole.RepositoryBaseline, "Passed");
        var service = await CreateServiceAsync(db);
        var config = new ExperimentConfig { CandidateLimit = 5, MaxCoverageThreshold = 1.0 };

        var first = await service.SelectCandidateMethodsAsync(config, true, 1);
        await SeedTestRunAsync(db, 2, TestReportRole.AttemptMeasurement, "Failed");
        await SeedTestRunAsync(db, 3, TestReportRole.TargetedBaseline, "Failed");
        var second = await service.SelectCandidateMethodsAsync(config, true, 2);

        Assert.Equal(11, Assert.Single(first).MemberId);
        Assert.Equal(11, Assert.Single(second).MemberId);
        Assert.NotEqual(first[0].CandidateInventoryId, second[0].CandidateInventoryId);
        var saved = await db.CandidateInventory.AsNoTracking().ToListAsync();
        Assert.Equal([(1, 10), (1, 11), (2, 10), (2, 11)],
            saved.Select(x => (x.ExperimentRunId!.Value, x.SourceMemberId)).Order());
        Assert.All(saved, x => Assert.Equal(1, x.BaselineTestRunId));
        Assert.All(saved, x => Assert.Equal(x.SourceMemberId == 10, x.IneligibilityReason.Length > 0));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task SelectCandidateMethodsAsync_WithAList_TakesItsMethodsInItsOrder()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedSelectionProjectAsync(db);
        var service = await CreateServiceAsync(db);
        ListedCandidate target = Listed("Target"), direct = Listed("DirectTarget");

        // The limit has no say: the list has as many as it has.
        var config = new ExperimentConfig { CandidateLimit = 1, MaxCoverageThreshold = 1.0 };
        var selected = await service.SelectCandidateMethodsAsync(config, onlyThese: [target, direct]);
        var turned = await service.SelectCandidateMethodsAsync(config, onlyThese: [direct, target]);

        Assert.Equal([10, 11], selected.Select(x => x.MemberId));
        Assert.Equal([11, 10], turned.Select(x => x.MemberId));
        Assert.All(selected, x => Assert.NotNull(x.CandidateInventoryId));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task SelectCandidateMethodsAsync_ListWithMethodsThatNoLongerFit_NamesEachWithItsReason()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedSelectionProjectAsync(db);
        await SeedTestRunAsync(db, 1, TestReportRole.RepositoryBaseline, "Passed");
        db.Members.Add(new MemberEntity
        {
            Id = 12, ObjectEntityId = 1, Name = "Unmeasured", Signature = "Unmeasured", Kind = "method",
            ContentHash = "unmeasured"
        });
        await db.SaveChangesAsync();
        var service = await CreateServiceAsync(db);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.SelectCandidateMethodsAsync(
            new ExperimentConfig { CandidateLimit = 5, MaxCoverageThreshold = 1.0 }, true, null,
            [
                Listed("DirectTarget"), Listed("Target"), Listed("Gone"), Listed("Unmeasured"),
                new ListedCandidate { Path = "src/Other.cs", Id = "DirectTarget" }
            ]));

        Assert.Contains("4 of the 5 candidate(s)", error.Message);
        Assert.Contains("Target in src/Source/TargetService.cs: No test reaches it, and the config", error.Message);
        Assert.Contains("Gone in src/Source/TargetService.cs: it isn't in the code", error.Message);
        Assert.Contains("Unmeasured in src/Source/TargetService.cs: neither its coverage nor its mutants were measured", error.Message);
        Assert.Contains("DirectTarget in src/Other.cs: it is in another file", error.Message);
        Assert.DoesNotContain("DirectTarget in src/Source", error.Message);
    }

    private static ListedCandidate Listed(string id)
    {
        return new ListedCandidate { Path = "src/Source/TargetService.cs", Id = id };
    }

    internal static async Task SeedTestRunAsync(TestMapDbContext db, int id, string role, string outcome)
    {
        db.TestRuns.Add(new TestRunEntity { Id = id, RunId = $"run{id}", ReportRole = role, CreatedAt = EvidenceTime(id) });
        db.TestResults.Add(new TestResultEntity
        {
            TestRunId = id, MethodId = 21, TestId = "21", TestName = "DirectTarget_InvokesProductionMethod", Outcome = outcome
        });
        await db.SaveChangesAsync();
    }

    [Theory]
    [InlineData("direct")]
    [InlineData("indirect")]
    [Trait("Category", "Unit")]
    public async Task GetMethodContextAsync_NeverPairsWithAttemptGeneratedTest(string route)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedProjectAsync(db, includeDirectInvocation: route == "direct");
        if (route == "indirect") await SeedIndirectInvocationAsync(db);

        var service = await CreateServiceAsync(db);

        var fromRepositoryTest = await service.GetMethodContextAsync(10);
        var test = await db.Members.SingleAsync(x => x.Id == 20);
        test.OriginKind = MemberOrigin.LlmAttempt;
        test.OriginAttemptId = 5;
        await db.SaveChangesAsync();
        var fromGeneratedTest = await service.GetMethodContextAsync(10);

        Assert.Equal(20, fromRepositoryTest!.Method.ExistingTestMemberId);
        Assert.Null(fromGeneratedTest!.Method.ExistingTestMemberId);
        Assert.DoesNotContain("Target_InvokesProductionMethod()", fromGeneratedTest.ExampleTest);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task GetMethodContextAsync_UsesOnlyRepositoryBaselineCoverageAndMutants()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedProjectAsync(db, includeDirectInvocation: true);
        await SeedEvidenceAsync(db, 1, TestReportRole.RepositoryBaseline, lineRate: 0.25);
        await SeedEvidenceAsync(db, 2, TestReportRole.TargetedBaseline, lineRate: 0.5);
        await SeedEvidenceAsync(db, 3, TestReportRole.AttemptMeasurement, lineRate: 0.75);
        var service = await CreateServiceAsync(db);

        var context = await service.GetMethodContextAsync(10);

        Assert.Equal(0.25, context!.Method.BaselineCoverage);
        Assert.Contains("Line 101:", context.CoverageGapSummary);
        Assert.Contains("Mutant 1:", context.MutationSummary);
        Assert.DoesNotContain("Mutant 2:", context.MutationSummary);
        Assert.DoesNotContain("Mutant 3:", context.MutationSummary);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task GetMethodContextAsync_AMutantThatTestsRan_NamesTheTestsAndTheLineInTheFile()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedProjectAsync(db, includeDirectInvocation: true);
        await SeedEvidenceAsync(db, 1, TestReportRole.RepositoryBaseline, lineRate: 0.25);
        db.MutantTests.Add(new MutantTestEntity { MutantResultId = 1, TestMemberId = 20 });
        await db.SaveChangesAsync();
        var test = await db.Members.SingleAsync(x => x.Id == 20);
        var type = await db.Objects.SingleAsync(x => x.Id == test.ObjectEntityId);
        var method = await db.Members.SingleAsync(x => x.Id == 10);
        var service = await CreateServiceAsync(db);

        var context = await service.GetMethodContextAsync(10);

        Assert.Contains($"run by: {type.Name}.{test.Name}", context!.MutationSummary);
        // The mutant is on the method's second line, and lines in a prompt count from 1.
        Assert.Contains($", line {method.Location.StartLineNumber + 2}", context.MutationSummary);
    }

    [Theory]
    [InlineData(false, 0.75, "Mutant 2:", "Mutant 1:")]
    [InlineData(true, 0.25, "Mutant 1:", "Mutant 2:")]
    [Trait("Category", "Unit")]
    public async Task GetMethodContextAsync_WithSeveralBaselines_HonoursTheCutoff(
        bool useCutoff,
        double expectedCoverage,
        string expectedMutant,
        string otherMutant)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var db = await CreateDatabaseAsync(connection);
        await SeedProjectAsync(db, includeDirectInvocation: true);
        await SeedEvidenceAsync(db, 1, TestReportRole.RepositoryBaseline, lineRate: 0.25);
        await SeedEvidenceAsync(db, 2, TestReportRole.RepositoryBaseline, lineRate: 0.75);
        var service = await CreateServiceAsync(db);

        var context = await service.GetMethodContextAsync(
            10,
            useCutoff ? EvidenceTime(1).AddMinutes(30) : null);

        Assert.Equal(expectedCoverage, context!.Method.BaselineCoverage);
        Assert.Contains(expectedMutant, context.MutationSummary);
        Assert.DoesNotContain(otherMutant, context.MutationSummary);
    }

    private static DateTime EvidenceTime(int id)
    {
        return new DateTime(2026, 11, 16, 0, 0, 0, DateTimeKind.Utc).AddHours(id);
    }

    /// <summary>
    /// Adds one coverage report and one mutation report for member 10, with a gap on line 100 + id
    /// and one surviving mutant numbered id.
    /// </summary>
    private static async Task SeedEvidenceAsync(TestMapDbContext db, int id, string role, double lineRate)
    {
        db.CoverageReports.Add(new CoverageReportEntity
        {
            Id = id,
            ReportRole = role,
            CreatedAt = EvidenceTime(id)
        });
        db.MemberCoverages.Add(new MemberCoverageEntity
        {
            Id = id,
            CoverageReportId = id,
            MemberId = 10,
            LineRate = lineRate
        });
        db.CoverageGaps.Add(new CoverageGapEntity
        {
            Id = id,
            MemberCoverageId = id,
            LineNumber = 100 + id,
            GapKind = "UncoveredLine"
        });
        db.MutationTestingReports.Add(new MutationTestingReportEntity
        {
            Id = id,
            ReportRole = role,
            CreatedAt = EvidenceTime(id)
        });
        db.MutantResults.Add(new MutantResultEntity
        {
            Id = id,
            MutationTestingReportId = id,
            StrykerMutantId = id.ToString(),
            Status = "Survived",
            Mutant = new MutantEntity { Id = id, MemberId = 10, StartLine = 1, EndLine = 1, ContentHash = id.ToString() }
        });
        await db.SaveChangesAsync();
    }

    internal static async Task<TestMapDbContext> CreateDatabaseAsync(SqliteConnection connection)
    {
        var options = new DbContextOptionsBuilder<TestMapDbContext>()
            .UseSqlite(connection)
            .Options;
        var db = new TestMapDbContext(options);
        await db.Database.EnsureCreatedAsync();
        await TestDatabase.AddAttemptsAsync(db);
        db.ChangeTracker.Tracked += (_, args) =>
        {
            if (args.FromQuery) return;
            if (args.Entry.Entity is CoverageReportEntity report)
            {
                report.MeasurementPolicyVersion = "coverage-integrity-v1";
                report.HasUsableCoverage = true;
                report.CollectionStatus = "Mapped";
            }
            else if (args.Entry.Entity is MemberCoverageEntity coverage)
            {
                coverage.AttributionStatus = "Mapped";
                coverage.LineCountsAvailable = true;
            }
        };
        return db;
    }

    private static int[] ReadAccessPath(CandidateInventoryEntity item)
    {
        using var trace = JsonDocument.Parse(item.TraceJson);
        return trace.RootElement.GetProperty("AccessPath").GetProperty("PathMemberIds")
            .EnumerateArray().Select(x => x.GetInt32()).ToArray();
    }

    private static async Task RefreshSourceTestMappingsAsync(TestMapDbContext db)
    {
        var projectContext = new ProjectContext(new ProjectModel { DbId = 1 });
        var service = new SourceTestMappingRefreshService(
            projectContext,
            db,
            new TestTraceService(await BuildTestMappingsAsync(db)));
        var observed = (await db.Members.Select(x => x.Id).ToListAsync()).ToHashSet();
        await service.RefreshAsync([1], observed, MemberAnalysisOrigin.Baseline());
    }

    private static async Task<List<SourceTestMappingEntity>> BuildTestMappingsAsync(TestMapDbContext db)
    {
        var members = await (
                from member in db.Members
                join sourceObject in db.Objects on member.ObjectEntityId equals sourceObject.Id
                join sourceFile in db.Files on sourceObject.FileId equals sourceFile.Id
                join sourceProject in db.CSharpProjects on sourceFile.CSharpProjectId equals sourceProject.Id
                select new
                {
                    member.Id,
                    member.Name,
                    member.IsTestMember,
                    member.Kind,
                    sourceObject.IsTestObject,
                    sourceProject.BuildMetadata.IsTestProject
                })
            .ToDictionaryAsync(x => x.Id);
        var productionIds = members.Values
            .Where(x => x.Kind == "method" && !x.IsTestMember && !x.IsTestObject && !x.IsTestProject)
            .Select(x => x.Id)
            .ToHashSet();
        var edgesByCaller = await db.Invocations
            .Where(x => x.InvokedMemberId.HasValue)
            .GroupBy(x => x.MemberId)
            .ToDictionaryAsync(
                x => x.Key,
                x => x.Select(invocation => invocation.InvokedMemberId!.Value).Distinct().ToList());
        var mappings = new List<SourceTestMappingEntity>();
        foreach (var testMember in members.Values.Where(x => x.IsTestMember && x.Kind == "method"))
        {
            var queue = new Queue<IReadOnlyList<int>>();
            queue.Enqueue([testMember.Id]);
            while (queue.Count > 0)
            {
                var path = queue.Dequeue();
                if (!edgesByCaller.TryGetValue(path[^1], out var targets)) continue;
                foreach (var target in targets)
                {
                    if (path.Contains(target)) continue;
                    var nextPath = path.Concat([target]).ToList();
                    if (productionIds.Contains(target))
                    {
                        mappings.Add(new SourceTestMappingEntity
                        {
                            SourceMemberId = target,
                            TestMemberId = testMember.Id,
                            LinkKind = nextPath.Count == 2 ? LinkKind.Direct : LinkKind.Helper,
                            AccessPathStrategy = nextPath.Count == 2 ? "DirectPublicCall" : "HelperMediatedPath",
                            PathLength = nextPath.Count - 1,
                            Summary = "Trace of a test.",
                            ResolverVersion = "test-trace",
                            CreatedAt = DateTime.UtcNow,
                            TraceSteps = BuildTestTraceSteps(nextPath)
                        });
                    }
                    else
                    {
                        queue.Enqueue(nextPath);
                    }
                }
            }
        }

        return mappings
            .GroupBy(x => new { x.SourceMemberId, x.TestMemberId })
            .Select(x => x.OrderBy(mapping => mapping.PathLength).First())
            .ToList();
    }

    private static List<SourceTestMappingTraceStepEntity> BuildTestTraceSteps(IReadOnlyList<int> path)
    {
        var steps = new List<SourceTestMappingTraceStepEntity>();
        for (var index = 0; index < path.Count - 1; index++)
            steps.Add(new SourceTestMappingTraceStepEntity
            {
                StepIndex = index,
                FromMemberId = path[index],
                ToMemberId = path[index + 1]
            });

        return steps;
    }

    internal static async Task<MethodSelectionService> CreateServiceAsync(
        TestMapDbContext db,
        int? maxIndirectInvocationDepth = null,
        TaskCatalog? tasks = null,
        ILogEventSink? log = null)
    {
        await RefreshSourceTestMappingsAsync(db);
        var config = new TestMapConfig();
        if (maxIndirectInvocationDepth.HasValue)
            config.TestingConfig.GenerationConfig.TargetSelection.MaxIndirectInvocationDepth =
                maxIndirectInvocationDepth.Value;
        var project = new ProjectModel(config: config)
        {
            DbId = 1,
            Projects =
            [
                new CSharpProjectModel([], [], [])
                {
                    Id = 1,
                    SolutionId = 1,
                    FilePath = "src/Source/Source.csproj",
                    BuildMetadata = new ProjectBuildMetadataModel { DefaultBuildTarget = "net10.0" }
                },
                new CSharpProjectModel([], [], [])
                {
                    Id = 2,
                    SolutionId = 1,
                    FilePath = "tests/Source.Tests/Source.Tests.csproj",
                    BuildMetadata = new ProjectBuildMetadataModel
                    {
                        IsTestProject = true,
                        DefaultBuildTarget = "net10.0",
                        Notes = "xunit"
                    }
                }
            ]
        };
        var projectContext = new ProjectContext(project);
        var selector = new CandidateMethodSelector(
            projectContext,
            db,
            config,
            [new ExistingCandidateSelectionStrategy()]);

        // The project makes its logger itself, together with its log file.
        if (log != null)
            typeof(ProjectModel).GetProperty(nameof(ProjectModel.Logger))!.SetValue(
                project, new LoggerConfiguration().WriteTo.Sink(log).CreateLogger());
        return new MethodSelectionService(
            projectContext,
            db,
            selector,
            new CandidateInventoryRepository(db),
            tasks: tasks);
    }

    private static async Task SeedProjectAsync(TestMapDbContext db, bool includeDirectInvocation)
    {
        db.Projects.Add(new ProjectEntity
        {
            Id = 1,
            Owner = "owner",
            RepoName = "repo",
            DirectoryPath = ".",
            ContentHash = "project"
        });
        db.CSharpSolutions.Add(new CSharpSolutionEntity
        {
            Id = 1,
            FilePath = "repo.sln",
        });
        db.CSharpProjects.AddRange(
            new CSharpProjectEntity
            {
                Id = 1,
                SolutionId = 1,
                FilePath = "src/Source/Source.csproj",
                BuildMetadata = new ProjectBuildMetadataModel { DefaultBuildTarget = "net10.0" },
            },
            new CSharpProjectEntity
            {
                Id = 2,
                SolutionId = 1,
                FilePath = "tests/Source.Tests/Source.Tests.csproj",
                BuildMetadata = new ProjectBuildMetadataModel
                {
                    IsTestProject = true,
                    DefaultBuildTarget = "net10.0",
                    Notes = "xunit"
                },
            });
        db.Files.AddRange(
            new FileEntity
            {
                Id = 1,
                CSharpProjectId = 1,
                FilePath = "src/Source/TargetService.cs",
            },
            new FileEntity
            {
                Id = 2,
                CSharpProjectId = 2,
                FilePath = "tests/Source.Tests/TargetServiceTests.cs",
                UsingStatements = ["using Xunit;"],
            });
        db.Objects.AddRange(
            new ObjectEntity
            {
                Id = 1,
                FileId = 1,
                Namespace = "Source",
                Name = "TargetService",
                Signature = "T:Source.TargetService",
                Kind = "class",
                FullString = "namespace Source; public class TargetService { public int Target() => 1; }"
            },
            new ObjectEntity
            {
                Id = 2,
                FileId = 2,
                Namespace = "Source.Tests",
                Name = "TargetServiceTests",
                Signature = "T:Source.Tests.TargetServiceTests",
                Kind = "class",
                IsTestObject = true,
                TestFramework = "xUnit",
                FullString = "namespace Source.Tests; public class TargetServiceTests { [Fact] public void Target_InvokesProductionMethod() { new Source.TargetService().Target(); } }"
            });
        db.Members.AddRange(
            new MemberEntity
            {
                Id = 10,
                ObjectEntityId = 1,
                Name = "Target",
                Signature = "Target",
                Kind = "method",
                FullString = "public int Target() => 1;",
                Location = new Location(1, 1, 1, 1),
                ContentHash = "source-member"
            },
            new MemberEntity
            {
                Id = 20,
                ObjectEntityId = 2,
                Name = "Target_InvokesProductionMethod",
                Signature = "Target_InvokesProductionMethod",
                Kind = "method",
                IsTestMember = true,
                FullString = "[Fact] public void Target_InvokesProductionMethod() { new Source.TargetService().Target(); }",
                Location = new Location(1, 1, 1, 1),
                ContentHash = "test-member"
            });

        if (includeDirectInvocation)
        {
            db.Invocations.Add(new InvocationEntity
            {
                Id = 1,
                MemberId = 20,
                InvokedMemberId = 10,
                FullString = "Target()",
                ContentHash = "invocation"
            });
        }

        await db.SaveChangesAsync();
    }

    internal static async Task SeedSelectionProjectAsync(TestMapDbContext db)
    {
        await SeedProjectAsync(db, includeDirectInvocation: false);

        db.Objects.Add(new ObjectEntity
        {
            Id = 3,
            FileId = 1,
            Namespace = "Source",
            Name = "DirectService",
            Signature = "T:Source.DirectService",
            Kind = "class",
            FullString = "namespace Source; public class DirectService { public int DirectTarget() => 1; }"
        });
        db.Members.Add(new MemberEntity
        {
            Id = 11,
            ObjectEntityId = 3,
            Name = "DirectTarget",
            Signature = "DirectTarget",
            Kind = "method",
            FullString = "public int DirectTarget() => 1;",
            Location = new Location(2, 2, 2, 2),
            ContentHash = "direct-source-member"
        });
        db.Members.Add(new MemberEntity
        {
            Id = 21,
            ObjectEntityId = 2,
            Name = "DirectTarget_InvokesProductionMethod",
            Signature = "DirectTarget_InvokesProductionMethod",
            Kind = "method",
            IsTestMember = true,
            FullString = "[Fact] public void DirectTarget_InvokesProductionMethod() { new Source.DirectService().DirectTarget(); }",
            Location = new Location(2, 2, 2, 2),
            ContentHash = "direct-test-member"
        });
        db.Invocations.Add(new InvocationEntity
        {
            Id = 2,
            MemberId = 21,
            InvokedMemberId = 11,
            FullString = "DirectTarget()",
            ContentHash = "direct-invocation"
        });
        db.CoverageReports.Add(new CoverageReportEntity
        {
            Id = 1,
            LineRate = 0.5,
            BranchRate = 0.0,
            Complexity = 1,
            Version = "test",
            Timestamp = 1,
            LinesCovered = 1,
            LinesValid = 2
        });
        db.MemberCoverages.AddRange(
            new MemberCoverageEntity
            {
                Id = 1,
                MemberId = 10,
                CoverageReportId = 1,
                LineRate = 0.0,
                LinesValid = 1,
                Complexity = 1
            },
            new MemberCoverageEntity
            {
                Id = 2,
                MemberId = 11,
                CoverageReportId = 1,
                LineRate = 0.9,
                LinesCovered = 9,
                LinesValid = 10,
                Complexity = 1
            });

        await db.SaveChangesAsync();
    }

    private static async Task SeedIndirectInvocationAsync(TestMapDbContext db)
    {
        var target = await db.Members.SingleAsync(x => x.Id == 10);
        target.FullString = "private int Target() => 1;";
        target.Modifiers = ["private"];

        db.Members.Add(new MemberEntity
        {
            Id = 12,
            ObjectEntityId = 1,
            Name = "PublicTarget",
            Signature = "PublicTarget",
            Kind = "method",
            Modifiers = ["public"],
            FullString = "public int PublicTarget() => Target();",
            Location = new Location(2, 2, 2, 2),
            ContentHash = "public-entrypoint-member"
        });
        db.Invocations.AddRange(
            new InvocationEntity
            {
                Id = 2,
                MemberId = 12,
                InvokedMemberId = 10,
                FullString = "Target()",
                ContentHash = "source-to-private-invocation"
            },
            new InvocationEntity
            {
                Id = 3,
                MemberId = 20,
                InvokedMemberId = 12,
                FullString = "PublicTarget()",
                ContentHash = "test-to-public-entrypoint-invocation"
            });

        await db.SaveChangesAsync();
    }

    private static async Task SeedTwoHopIndirectInvocationAsync(TestMapDbContext db)
    {
        var target = await db.Members.SingleAsync(x => x.Id == 10);
        target.FullString = "private int Target() => 1;";
        target.Modifiers = ["private"];

        db.Members.AddRange(
            new MemberEntity
            {
                Id = 12,
                ObjectEntityId = 1,
                Name = "InnerEntrypoint",
                Signature = "InnerEntrypoint",
                Kind = "method",
                Modifiers = ["internal"],
                FullString = "internal int InnerEntrypoint() => Target();",
                Location = new Location(2, 2, 2, 2),
                ContentHash = "inner-entrypoint-member"
            },
            new MemberEntity
            {
                Id = 13,
                ObjectEntityId = 1,
                Name = "PublicEntrypoint",
                Signature = "PublicEntrypoint",
                Kind = "method",
                Modifiers = ["public"],
                FullString = "public int PublicEntrypoint() => InnerEntrypoint();",
                Location = new Location(3, 3, 3, 3),
                ContentHash = "outer-entrypoint-member"
            });
        db.Invocations.AddRange(
            new InvocationEntity
            {
                Id = 2,
                MemberId = 12,
                InvokedMemberId = 10,
                FullString = "Target()",
                ContentHash = "source-to-private-invocation"
            },
            new InvocationEntity
            {
                Id = 3,
                MemberId = 13,
                InvokedMemberId = 12,
                FullString = "InnerEntrypoint()",
                ContentHash = "outer-to-inner-invocation"
            },
            new InvocationEntity
            {
                Id = 4,
                MemberId = 20,
                InvokedMemberId = 13,
                FullString = "PublicEntrypoint()",
                ContentHash = "test-to-public-entrypoint-invocation"
            });

        await db.SaveChangesAsync();
    }

    private static async Task SeedCrossProductionProjectEntrypointAsync(TestMapDbContext db)
    {
        var target = await db.Members.SingleAsync(x => x.Id == 10);
        target.FullString = "internal int Target() => 1;";
        target.Modifiers = ["internal"];

        db.CSharpProjects.Add(new CSharpProjectEntity
        {
            Id = 3,
            SolutionId = 1,
            FilePath = "src/Api/Api.csproj",
            BuildMetadata = new ProjectBuildMetadataModel { DefaultBuildTarget = "net10.0" },
        });
        db.Files.Add(new FileEntity
        {
            Id = 3,
            CSharpProjectId = 3,
            FilePath = "src/Api/ApiEntrypoint.cs",
        });
        db.Objects.Add(new ObjectEntity
        {
            Id = 3,
            FileId = 3,
            Namespace = "Api",
            Name = "ApiEntrypoint",
            Signature = "T:Api.ApiEntrypoint",
            Kind = "class",
            FullString = "namespace Api; public class ApiEntrypoint { public int CallCore() => new Source.TargetService().Target(); }"
        });
        db.Members.Add(new MemberEntity
        {
            Id = 40,
            ObjectEntityId = 3,
            Name = "ApiEntrypoint",
            Signature = "ApiEntrypoint",
            Kind = "method",
            Modifiers = ["public"],
            FullString = "public int ApiEntrypoint() => new Source.TargetService().Target();",
            Location = new Location(4, 4, 4, 4),
            ContentHash = "api-entrypoint-member"
        });
        db.Invocations.AddRange(
            new InvocationEntity
            {
                Id = 2,
                MemberId = 40,
                InvokedMemberId = 10,
                FullString = "Target()",
                ContentHash = "api-to-core-invocation"
            },
            new InvocationEntity
            {
                Id = 3,
                MemberId = 20,
                InvokedMemberId = 40,
                FullString = "ApiEntrypoint()",
                ContentHash = "test-to-api-invocation"
            });

        await db.SaveChangesAsync();
    }

    private static async Task SeedHelperMediatedInvocationAsync(TestMapDbContext db)
    {
        var target = await db.Members.SingleAsync(x => x.Id == 10);
        target.FullString = "private int Target() => 1;";
        target.Modifiers = ["private"];

        db.Members.AddRange(
            new MemberEntity
            {
                Id = 12,
                ObjectEntityId = 1,
                Name = "PublicTarget",
                Signature = "PublicTarget",
                Kind = "method",
                Modifiers = ["public"],
                FullString = "public int PublicTarget() => Target();",
                Location = new Location(2, 2, 2, 2),
                ContentHash = "public-entrypoint-member"
            },
            new MemberEntity
            {
                Id = 30,
                ObjectEntityId = 2,
                Name = "CreateTargetResult",
                Signature = "CreateTargetResult",
                Kind = "method",
                FullString = "private static int CreateTargetResult() { return new Source.TargetService().PublicTarget(); }",
                Location = new Location(3, 3, 3, 3),
                ContentHash = "helper-member"
            },
            new MemberEntity
            {
                Id = 31,
                ObjectEntityId = 2,
                Name = "_sut",
                Signature = "_sut",
                Kind = "field",
                FullString = "private readonly TargetService _sut;",
                Location = new Location(4, 4, 4, 4),
                ContentHash = "field-member"
            },
            new MemberEntity
            {
                Id = 32,
                ObjectEntityId = 2,
                Name = "Subject",
                Signature = "Subject",
                Kind = "property",
                FullString = "private TargetService Subject { get; }",
                Location = new Location(5, 5, 5, 5),
                ContentHash = "property-member"
            },
            new MemberEntity
            {
                Id = 33,
                ObjectEntityId = 2,
                Name = "SetUp",
                Signature = "SetUp",
                Kind = "method",
                Attributes = ["SetUp"],
                FullString = "[SetUp] public void SetUp() { }",
                Location = new Location(6, 6, 6, 6),
                ContentHash = "setup-member"
            },
            new MemberEntity
            {
                Id = 34,
                ObjectEntityId = 2,
                Name = "TargetServiceTests",
                Signature = "TargetServiceTests",
                Kind = "constructor",
                FullString = "public TargetServiceTests() { }",
                Location = new Location(7, 7, 7, 7),
                ContentHash = "constructor-member"
            },
            new MemberEntity
            {
                Id = 35,
                ObjectEntityId = 2,
                Name = "BuildTargetService",
                Signature = "BuildTargetService",
                Kind = "method",
                FullString = "private TargetService BuildTargetService() => new TargetService();",
                Location = new Location(8, 8, 8, 8),
                ContentHash = "builder-member"
            },
            new MemberEntity
            {
                Id = 36,
                ObjectEntityId = 2,
                Name = "CreateTargetService",
                Signature = "CreateTargetService",
                Kind = "method",
                FullString = "private TargetService CreateTargetService() => new TargetService();",
                Location = new Location(9, 9, 9, 9),
                ContentHash = "factory-member"
            },
            new MemberEntity
            {
                Id = 37,
                ObjectEntityId = 2,
                Name = "SubjectInstance",
                Signature = "SubjectInstance",
                Kind = "method",
                FullString = "private TargetService SubjectInstance() => new TargetService();",
                Location = new Location(10, 10, 10, 10),
                ContentHash = "compatible-return-member"
            });
        db.Invocations.AddRange(
            new InvocationEntity
            {
                Id = 2,
                MemberId = 12,
                InvokedMemberId = 10,
                FullString = "Target()",
                ContentHash = "source-to-private-invocation"
            },
            new InvocationEntity
            {
                Id = 3,
                MemberId = 30,
                InvokedMemberId = 12,
                FullString = "PublicTarget()",
                ContentHash = "helper-to-public-entrypoint-invocation"
            },
            new InvocationEntity
            {
                Id = 4,
                MemberId = 20,
                InvokedMemberId = 30,
                FullString = "CreateTargetResult()",
                ContentHash = "test-to-helper-invocation"
            });

        await db.SaveChangesAsync();
    }

    private sealed class TestTraceService : IRoslynSourceTestTraceService
    {
        private readonly List<SourceTestMappingEntity> _mappings;

        public TestTraceService(List<SourceTestMappingEntity> mappings)
        {
            _mappings = mappings;
        }

        public Task<List<SourceTestMappingEntity>?> TraceAsync(
            int solutionId,
            IReadOnlySet<int> indexMemberIds,
            IReadOnlySet<int> testMemberIds,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<List<SourceTestMappingEntity>?>(_mappings);
        }
    }
}
