using Microsoft.EntityFrameworkCore;
using TestMap.Experiments.RedundantTests;
using TestMap.Experiments.Reporting;
using TestMap.Models.Code;
using TestMap.Models.Configuration.Runtime;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Entities.MutationTesting;
using TestMap.Persistence.Ef.Entities.Testing;
using TestMap.Services.TestExecution.Images;

namespace TestMap.UnitTests.RedundantTests;

/// <summary>The command from the saved data to the file.</summary>
[Trait("Category", "Unit")]
public sealed class RedundantTestReportTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("testmap redundant -").FullName;

    private string Target => Path.Combine(_folder, "lists", "redundant.csv");
    private FilePathConfig Paths => new()
    {
        OutputDirPath = Path.Combine(_folder, "Output"), TargetFilePath = Path.Combine(_folder, "targets.yaml")
    };

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task ARepository_GivesEveryTestWithItsVerdict()
    {
        await AddRepositoryAsync();
        await AddImageAsync("bin/a.dll Shop.PriceTests Shop.PriceTests.Flaky(1)");

        var summary = await RedundantTestReport.WriteAsync(Paths, Target);

        Assert.Equal((1, 7, 4, 3, 2), (summary.Repositories, summary.Tests, summary.Judged, summary.Redundant, summary.CanGo));
        Assert.Empty(summary.WithoutFlakyTests);
        var rows = Read().Where(x => x["attempt_id"].Length == 0).ToList();
        Assert.Equal(
            [
                "Fails|not-judged|false||Its outcome in the test run was 'Failed'.|0|0|0|0",
                "Flaky|not-judged|false||It is flaky: it passed in one check run of the image and failed in another.|1|1|0|0",
                "Less|possibly-redundant|true|Shop.PriceTests.Of||0|1|0|0",
                "NeverRan|not-judged|false||It isn't in the results of the test run.|0|0|0|0",
                "Of|possibly-redundant|false|Shop.PriceTests.OfCopy||1|2|0|0",
                "OfCopy|possibly-redundant|true|Shop.PriceTests.Of||1|2|0|0",
                "Only|needed|false|||2|2|1|1"
            ],
            rows.Select(x => string.Join('|',
                x["test"].Replace("Shop.PriceTests.", ""), x["verdict"], x["can_go"], x["replaced_by"], x["reason"],
                x["mutants_killed"], x["mutants_run"], x["only_it_kills"], x["only_it_runs"])));
        Assert.All(rows, x => Assert.Equal(("Owner/Repo@abc", "Shop.Tests/PriceTests.cs"), (x["repository"], x["file"])));
        Assert.Equal(rows[4]["member_id"], rows[5]["replaced_by_ids"]);
    }

    /// <summary>A test that an attempt added is compared with the repository's in the run that measured the attempt.</summary>
    [Fact]
    public async Task AnAttempt_SaysWhetherItsTestRepeats()
    {
        await AddRepositoryAsync();

        var summary = await RedundantTestReport.WriteAsync(Paths, Target);

        Assert.Equal((2, 1), (summary.Generated, summary.Repeating));
        Assert.Equal(["Owner/Repo@abc"], summary.WithoutFlakyTests);
        Assert.Equal(
            [
                "1|Shop.PriceTests.New|needed||", "2|Shop.PriceTests.Again|possibly-redundant|Shop.PriceTests.Of|",
                "3|Shop.PriceTests.Broken|not-judged||It isn't in the results of the test run."
            ],
            Read().Where(x => x["attempt_id"].Length > 0).Select(x => string.Join('|',
                x["attempt_id"], x["test"], x["verdict"], x["replaced_by"] + x["can_go"], x["reason"])));
    }

    /// <summary>A report that stopped at the first failing test, or has no lists, can't say that a test is redundant.</summary>
    [Theory]
    [InlineData("UPDATE mutation_testing_reports SET ran_all_tests = 0")]
    [InlineData("UPDATE mutant_results SET other_tests_reached = NULL WHERE id = 1")]
    [InlineData("DELETE FROM mutation_testing_reports")]
    public async Task WithoutWholeLists_NothingIsJudged(string change)
    {
        await AddRepositoryAsync(change);

        var summary = await RedundantTestReport.WriteAsync(Paths, Target);

        Assert.Equal((7, 0, 0), (summary.Tests, summary.Judged, summary.Redundant));
        Assert.Contains("There is no report that says which tests killed each mutant.", Read().Select(x => x["reason"]));
    }

    /// <summary>A test that TestMap didn't find, and a killed mutant without a killer, keep the tests of that mutant from being judged.</summary>
    [Theory]
    [InlineData("UPDATE mutant_results SET other_tests_reached = 1 WHERE id = 1", "a test also runs")]
    [InlineData("UPDATE mutant_results SET other_tests_killed = 1 WHERE id = 1", "a test also kills")]
    [InlineData("UPDATE mutant_results SET status = 'Timeout' WHERE id = 1", "made the tests run too long")]
    [InlineData("UPDATE mutant_tests SET killed = 0 WHERE mutant_result_id = 1", "doesn't say by which test")]
    public async Task AListWithAGap_KeepsItsTestsFromBeingJudged(string change, string reason)
    {
        await AddRepositoryAsync(change);

        await RedundantTestReport.WriteAsync(Paths, Target);

        var rows = Read().Where(x => x["attempt_id"].Length == 0).ToDictionary(x => x["test"].Replace("Shop.PriceTests.", ""));
        Assert.Contains(reason, rows["Of"]["reason"]);
        Assert.Equal(("not-judged", "needed"), (rows["OfCopy"]["verdict"], rows["Only"]["verdict"]));
    }

    [Fact]
    public async Task AFileThatIsThere_IsLeftAlone()
    {
        await AddRepositoryAsync();
        Directory.CreateDirectory(Path.GetDirectoryName(Target)!);
        await File.WriteAllTextAsync(Target, "mine");

        await Assert.ThrowsAsync<InvalidOperationException>(() => RedundantTestReport.WriteAsync(Paths, Target));

        Assert.Equal("mine", await File.ReadAllTextAsync(Target));
    }

    /// <summary>
    /// A baseline with seven tests and three mutants, and three attempts. Of and OfCopy are equal, Less does less, and Only is the
    /// only one for the third mutant.
    /// </summary>
    private async Task AddRepositoryAsync(string? change = null)
    {
        var folder = Path.Combine(Paths.OutputDirPath, "Owner", "Repo", "abc");
        Directory.CreateDirectory(folder);
        await using var db = new TestMapDbContext(new DbContextOptionsBuilder<TestMapDbContext>()
            .UseSqlite($"Data Source={Path.Combine(folder, "analysis.db")};Pooling=False;Foreign Keys=False").Options);
        await new TestMapDatabaseInitializer().InitializeAsync(db);
        db.Projects.Add(new ProjectEntity { Owner = "Owner", RepoName = "Repo", LastAnalyzedCommit = "abc" });
        db.Files.Add(new FileEntity { Id = 1, CSharpProjectId = 1, FilePath = "Shop.Tests/PriceTests.cs" });
        db.Objects.Add(new ObjectEntity { Id = 1, FileId = 1, Namespace = "Shop", Name = "PriceTests", Kind = "class", IsTestObject = true });
        string[] names = ["Of", "OfCopy", "Less", "Only", "Flaky", "Fails", "NeverRan", "New", "Again", "Broken"];
        db.Members.AddRange(names.Select((name, index) => new MemberEntity
        {
            Id = index + 1, ObjectEntityId = 1, Name = name, Kind = "method", IsTestMember = true, Signature = name,
            ContentHash = name, OriginKind = index < 7 ? MemberOrigin.Baseline : MemberOrigin.LlmAttempt,
            OriginAttemptId = index < 7 ? null : index - 6
        }));
        await db.SaveChangesAsync();

        AddRun(db, 1, TestReportRole.RepositoryBaseline, ["Of", "OfCopy", "Less", "Only", "Flaky"],
            [("Of OfCopy Only Flaky", "Of OfCopy Only Flaky"), ("Of OfCopy Less", ""), ("Only", "Only")]);
        AddRun(db, 2, TestReportRole.AttemptMeasurement, ["Of", "Only", "New"], [("Of New", "Of New"), ("New", "New")]);
        AddRun(db, 3, TestReportRole.AttemptMeasurement, ["Of", "Only", "Again"], [("Of Again", "Of Again")]);
        await db.SaveChangesAsync();
        await TestDatabase.AddAttemptsAsync(db);
        await db.Database.ExecuteSqlAsync($"DELETE FROM attempts WHERE id > 3");
        await db.Database.ExecuteSqlAsync($"UPDATE attempts SET test_run_id = id + 1 WHERE id < 3");
        db.AttemptTests.AddRange(new[] { "New", "Again", "Broken" }.Select((name, index) =>
            new AttemptTestEntity { AttemptId = index + 1, TestName = name, MemberId = Id(name) }));
        await db.SaveChangesAsync();
        if (change != null) await db.Database.ExecuteSqlRawAsync(change);

        int Id(string name) => Array.IndexOf(names, name) + 1;

        void AddRun(TestMapDbContext to, int id, string role, string[] passed, (string Run, string Killed)[] mutants)
        {
            var results = passed.Select(x => (Name: x, Outcome: "Passed"));
            if (id == 1) results = results.Append(("Fails", "Failed"));
            to.TestRuns.Add(new TestRunEntity
            {
                Id = id, RunId = $"run {id}", ReportRole = role,
                Results = results.Select(x => new TestResultEntity { MethodId = Id(x.Name), TestId = x.Name, TestName = x.Name, Outcome = x.Outcome }).ToList(),
                MutationTestingReports =
                [
                    new MutationTestingReportEntity
                    {
                        ReportRole = role, RanAllTests = true,
                        Results = mutants.Select((mutant, index) => new MutantResultEntity
                        {
                            MutantId = index + 1, Status = mutant.Killed.Length > 0 ? "Killed" : "Survived",
                            OtherTestsReached = 0, OtherTestsKilled = 0,
                            Tests = mutant.Run.Split(' ').Select(x => new MutantTestEntity
                            {
                                TestMemberId = Id(x), Killed = mutant.Killed.Split(' ').Contains(x)
                            }).ToList()
                        }).ToList()
                    }
                ]
            });
        }
    }

    private async Task AddImageAsync(string flaky)
    {
        await SavedImageList.For(Paths).AddAsync(new SavedImage
        {
            Repository = "owner/repo", Commit = "abc", Image = "one", ImageId = "one", SavedAtUtc = "2027-01-01", CheckRuns = 3,
            Flaky = [flaky]
        });
    }

    private List<Dictionary<string, string>> Read()
    {
        var records = CsvRecords.Split(File.ReadAllText(Target)).Select(CsvRecords.Fields).ToList();
        return records.Skip(1).Select(x => records[0].Zip(x).ToDictionary(y => y.First, y => y.Second)).ToList();
    }
}
