using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.App;
using TestMap.Models;
using TestMap.Models.Code;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Services.TestExecution.Collection;

namespace TestMap.UnitTests.TestExecution.Collection;

public sealed class CollectTestResultsServiceTests : IDisposable
{
    private readonly List<string> _directoriesToDelete = [];
    private readonly List<SqliteConnection> _connectionsToDispose = [];

    /// <summary>
    /// Verifies that TRX files are parsed into test result models with outcomes, durations, and error messages.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task CollectAsync_WithTrxFile_ReturnsParsedTestResultsAndRawXml()
    {
        // Arrange
        var projectDirectory = CreateTemporaryDirectory();
        var coverageDirectory = Directory.CreateDirectory(Path.Combine(projectDirectory, "coverage")).FullName;
        var trxPath = Path.Combine(coverageDirectory, "results.trx");
        await File.WriteAllTextAsync(
            trxPath,
            """
            <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
              <Results>
                <UnitTestResult testName="PassingTest" outcome="Passed" duration="00:00:01.234" />
                <UnitTestResult testName="FailingTest" outcome="Failed" duration="00:00:02">
                  <Output>
                    <ErrorInfo>
                      <Message>Expected true but was false.</Message>
                    </ErrorInfo>
                  </Output>
                </UnitTestResult>
              </Results>
            </TestRun>
            """);
        await using var db = CreateDbContext();
        var service = new CollectTestResultsService(CreateContext(projectDirectory), db);

        // Act
        var (results, raw) = await service.CollectAsync("run-1", "2026-04-28");

        // Assert
        Assert.Equal(2, results.Count);
        Assert.All(results, result =>
        {
            Assert.Equal("run-1", result.RunId);
            Assert.Equal("2026-04-28", result.RunDate);
        });
        Assert.Contains(results, result =>
            result.TestName == "PassingTest" &&
            result.Outcome == "Passed" &&
            result.Duration == TimeSpan.FromMilliseconds(1234));
        Assert.Contains(results, result =>
            result.TestName == "FailingTest" &&
            result.Outcome == "Failed" &&
            result.ErrorMessage == "Expected true but was false.");
        Assert.Contains("UnitTestResult", raw);
    }

    /// <summary>
    /// Verifies that a missing coverage directory returns empty test results.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task CollectAsync_WithMissingCoverageDirectory_ReturnsEmptyResults()
    {
        // Arrange
        var projectDirectory = CreateTemporaryDirectory();
        await using var db = CreateDbContext();
        var service = new CollectTestResultsService(CreateContext(projectDirectory), db);

        // Act
        var (results, raw) = await service.CollectAsync("run-1", "2026-04-28");

        // Assert
        Assert.Empty(results);
        Assert.Equal(string.Empty, raw);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task CollectAsync_WithTrxDefinitions_MapsResultsToPersistedTestMembers()
    {
        var projectDirectory = CreateTemporaryDirectory();
        var coverageDirectory = Directory.CreateDirectory(Path.Combine(projectDirectory, "coverage")).FullName;
        var trxPath = Path.Combine(coverageDirectory, "results.trx");
        var testId = Guid.NewGuid().ToString();
        var executionId = Guid.NewGuid().ToString();
        await File.WriteAllTextAsync(
            trxPath,
            $"""
             <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
               <Results>
                 <UnitTestResult executionId="{executionId}" testId="{testId}" testName="Demo.Tests.CalculatorTests.Add_Works(value: 1)" outcome="Passed" duration="00:00:00.100" />
               </Results>
               <TestDefinitions>
                 <UnitTest name="Demo.Tests.CalculatorTests.Add_Works(value: 1)" id="{testId}">
                   <Execution id="{executionId}" />
                   <TestMethod className="Demo.Tests.CalculatorTests" name="Add_Works" />
                 </UnitTest>
               </TestDefinitions>
             </TestRun>
             """);
        await using var db = CreateDbContext();
        var memberId = await SeedTestMemberAsync(db, "Demo.Tests", "CalculatorTests", "Add_Works");
        var service = new CollectTestResultsService(CreateContext(projectDirectory), db);

        var (results, _) = await service.CollectAsync("run-1", "2026-04-28");

        var result = Assert.Single(results);
        Assert.Equal(memberId, result.MethodId);
    }

    /// <summary>Results name the outer class, so a test in an inner class is found also when another has its name.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task CollectAsync_InnerClassesThatShareAName_FindTheirOwnTests()
    {
        var projectDirectory = CreateTemporaryDirectory();
        var coverageDirectory = Directory.CreateDirectory(Path.Combine(projectDirectory, "coverage")).FullName;
        string[] classes = ["Demo.ReaderTests+Empty", "Demo.WriterTests+Empty", "Demo.CaseTests`1", "Demo.CaseTests"];
        await File.WriteAllTextAsync(
            Path.Combine(coverageDirectory, "results.trx"),
            $"""
             <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
               <Results>
                 {string.Concat(classes.Select((x, i) => $"<UnitTestResult testId=\"{i}\" testName=\"{x}\" outcome=\"Passed\" duration=\"00:00:01\" />"))}
               </Results>
               <TestDefinitions>
                 {string.Concat(classes.Select((x, i) => $"<UnitTest id=\"{i}\"><TestMethod className=\"{x}\" name=\"Throws\" /></UnitTest>"))}
               </TestDefinitions>
             </TestRun>
             """);
        await using var db = CreateDbContext();
        var expected = new List<int?>();
        foreach (var name in classes)
            expected.Add(await SeedTestMemberAsync(
                db, "Demo", name.Split('.', '+')[^1].Split('`')[0], "Throws", "T:" + name.Replace('+', '.')));

        var (results, _) = await new CollectTestResultsService(CreateContext(projectDirectory), db)
            .CollectAsync("run-1", "2026-04-28");

        Assert.Equal(expected, results.Select(x => x.MethodId));
    }

    /// <summary>
    /// NUnit gives cases with the same arguments one id, and a test project with two frameworks reports each test twice.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task CollectAsync_SaysWhichProjectFrameworkAndRepeatAResultIsOf()
    {
        var projectDirectory = CreateTemporaryDirectory();
        var coverageDirectory = Directory.CreateDirectory(Path.Combine(projectDirectory, "coverage")).FullName;
        foreach (var framework in new[] { "net8.0", "net10.0" })
            await File.WriteAllTextAsync(
                Path.Combine(coverageDirectory, $"{framework}.trx"),
                $"""
                 <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                   <Results>
                     <UnitTestResult testId="a" testName="Case(1)" outcome="Passed" duration="00:00:01" />
                     <UnitTestResult testId="a" testName="Case(1)" outcome="Failed" duration="00:00:01" />
                   </Results>
                   <TestDefinitions>
                     <UnitTest id="a"><TestMethod codeBase="/app/project/tests/Two/Demo.Tests/bin/Release/{framework}/Demo.Tests.dll" className="Demo.T" name="Case" /></UnitTest>
                   </TestDefinitions>
                 </TestRun>
                 """);
        await using var db = CreateDbContext();
        var projects = new[] { "One", "Two" }.Select(x => new CSharpProjectEntity
        {
            SolutionId = 1, FilePath = Path.Combine(projectDirectory, "tests", x, "Demo.Tests", "Demo.Tests.csproj")
        }).ToList();
        db.CSharpProjects.AddRange(projects);
        await db.SaveChangesAsync();

        var (results, _) = await new CollectTestResultsService(CreateContext(projectDirectory), db)
            .CollectAsync("run-1", "2026-04-28");

        Assert.Equal(
            ["net10.0 0 Passed", "net10.0 1 Failed", "net8.0 0 Passed", "net8.0 1 Failed"],
            results.Select(x => $"{x.TargetFramework} {x.RepeatNumber} {x.Outcome}").Order(StringComparer.Ordinal));
        Assert.All(results, x =>
        {
            Assert.Null(x.MethodId);
            Assert.Equal(projects[1].Id, x.TestProjectId);
            Assert.Equal("Demo.Tests.dll", x.TestAssembly);
            Assert.Equal("a", x.TestId);
        });
    }

    /// <summary>NUnit writes the arguments into the name of the method and of the class, and the logger then cuts at the last dot.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("Demo.Sums", "Add(1)", "Add")]
    [InlineData("Demo.Sums", "Add(\"a.b (c)\",null)", "Add")]
    [InlineData("Demo.Sums", "Add", "Add")]
    [InlineData("Demo.Sums.Add(1", "5d)", "Add")]
    [InlineData("Demo.Sums(\"x\")", "Add(1)", "Add")]
    [InlineData("Demo.Sums+Inner", "Add(1)", "InnerAdd")]
    [InlineData("Demo.Typed<Int32>", "Add(1)", "TypedAdd")]
    [InlineData("Demo.Typed<Dictionary<String,Int32>>", "Add", "TypedAdd")]
    [InlineData("Demo.Typed<Int32,String>", "Add(1)", "TypedTwiceAdd")]
    [InlineData("Demo.Sums", "adds two numbers", null)]
    public async Task CollectAsync_NamesOfNUnit_FindTheMethod(string className, string name, string? expected)
    {
        var projectDirectory = CreateTemporaryDirectory();
        var coverageDirectory = Directory.CreateDirectory(Path.Combine(projectDirectory, "coverage")).FullName;
        var definition = new XElement(
            "TestRun",
            new XElement("Results", new XElement(
                "UnitTestResult", new XAttribute("testId", "a"), new XAttribute("testName", name), new XAttribute("outcome", "Passed"))),
            new XElement("TestDefinitions", new XElement(
                "UnitTest", new XAttribute("id", "a"),
                new XElement("TestMethod", new XAttribute("className", className), new XAttribute("name", name)))));
        await File.WriteAllTextAsync(Path.Combine(coverageDirectory, "results.trx"), definition.ToString());
        await using var db = CreateDbContext();
        // Every class has the method, so that its name alone isn't enough.
        var members = new Dictionary<string, int>
        {
            ["Add"] = await SeedTestMemberAsync(db, "Demo", "Sums", "Add", "T:Demo.Sums"),
            ["InnerAdd"] = await SeedTestMemberAsync(db, "Demo", "Inner", "Add", "T:Demo.Sums.Inner"),
            ["TypedAdd"] = await SeedTestMemberAsync(db, "Demo", "Typed", "Add", "T:Demo.Typed`1"),
            ["TypedTwiceAdd"] = await SeedTestMemberAsync(db, "Demo", "Typed", "Add", "T:Demo.Typed`2")
        };

        var (results, _) = await new CollectTestResultsService(CreateContext(projectDirectory), db)
            .CollectAsync("run-1", "2026-04-28");

        Assert.Equal(expected == null ? null : members[expected], Assert.Single(results).MethodId);
        Assert.Equal(name, results[0].TestName);
    }

    public void Dispose()
    {
        foreach (var directory in Enumerable.Reverse(_directoriesToDelete))
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }

        foreach (var connection in _connectionsToDispose)
            connection.Dispose();
    }

    private ProjectContext CreateContext(string projectDirectory)
    {
        return new ProjectContext(new ProjectModel(directoryPath: projectDirectory));
    }

    private string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "TestMap.UnitTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        _directoriesToDelete.Add(path);
        return path;
    }

    private TestMapDbContext CreateDbContext()
    {
        var connection = new SqliteConnection(TestDatabase.WithoutParents);
        connection.Open();
        _connectionsToDispose.Add(connection);

        var options = new DbContextOptionsBuilder<TestMapDbContext>()
            .UseSqlite(connection)
            .Options;
        var db = new TestMapDbContext(options);
        db.Database.EnsureCreated();
        return db;
    }

    private static async Task<int> SeedTestMemberAsync(
        TestMapDbContext db,
        string ns,
        string className,
        string methodName,
        string signature = "")
    {
        var file = new FileEntity
        {
            FilePath = Path.Combine("Demo.Tests", $"{className}{Guid.NewGuid():N}.cs")
        };
        db.Files.Add(file);
        await db.SaveChangesAsync();

        var obj = new ObjectEntity
        {
            FileId = file.Id,
            Namespace = ns,
            Name = className,
            Signature = signature,
            Kind = "class",
            Location = new Location(1, 1, 10, 10),
            IsTestObject = true
        };
        db.Objects.Add(obj);
        await db.SaveChangesAsync();

        var member = new MemberEntity
        {
            ObjectEntityId = obj.Id,
            Name = methodName,
            Kind = "method",
            FullString = $"public void {methodName}() {{ }}",
            Location = new Location(3, 3, 5, 5),
            IsTestMember = true
        };
        db.Members.Add(member);
        await db.SaveChangesAsync();

        return member.Id;
    }
}
