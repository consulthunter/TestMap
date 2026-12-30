using System.IO.Compression;
using TestMap.App;
using TestMap.Models;
using TestMap.Services.TestExecution.Collection;

namespace TestMap.UnitTests.TestExecution.Collection;

public sealed class CollectMutationTestingResultsServiceTests : IDisposable
{
    private readonly List<string> _directoriesToDelete = [];

    /// <summary>
    /// Verifies that Stryker mutation reports are loaded from the folder that the plan gave them.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task CollectAsync_WithMutationReport_ReturnsDeserializedReportAndRawJson()
    {
        // Arrange
        var projectDirectory = CreateTemporaryDirectory();
        var reportDirectory = Directory.CreateDirectory(
            Path.Combine(projectDirectory, "mutation", "Sample_run-1", "reports")).FullName;
        await File.WriteAllTextAsync(
            Path.Combine(reportDirectory, "mutation-report.json"),
            """
            {
              "projectRoot": "/app/project",
              "schemaVersion": "1.0",
              "files": {},
              "testFiles": {}
            }
            """);
        var service = new CollectMutationTestingResultsService(CreateContext(projectDirectory));

        // Act
        var (reports, raw) = await service.CollectAsync("run-1", ["Sample_run-1"]);

        // Assert
        var report = Assert.Single(reports);
        Assert.Equal("/app/project", report.projectRoot);
        Assert.Equal("1.0", report.schemaVersion);
        Assert.True(report.RanAllTests);
        Assert.Contains("\"projectRoot\": \"/app/project\"", raw);
    }

    /// <summary>The report is kept word for word beside the database, and its path doesn't depend on the machine.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task CollectAsync_KeepsTheReportCompressedBesideTheDatabase()
    {
        var checkout = CreateTemporaryDirectory();
        var output = CreateTemporaryDirectory();
        var json = """{ "schemaVersion": "1.0", "files": {}, "somethingTestMapDoesNotRead": "é" }""";
        await WriteReportAsync(checkout, "Sample_run-1", json);
        var service = new CollectMutationTestingResultsService(
            CreateContext(checkout, Path.Combine(output, "analysis.db")));

        await service.CollectAsync("run-1", ["Sample_run-1"]);
        var (reports, _) = await service.CollectAsync("run-1", ["Sample_run-1"]);

        Assert.Equal("mutation-reports/run-1/Sample_run-1.json.gz", Assert.Single(reports).SavedReportPath);
        var saved = Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
        await using var file = new GZipStream(File.OpenRead(saved), CompressionMode.Decompress);
        using var reader = new StreamReader(file);
        Assert.Equal(json, await reader.ReadToEndAsync());
    }

    /// <summary>The mutants still count when the report itself can't be kept.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task CollectAsync_WhenTheReportCannotBeKept_StillReturnsIt()
    {
        var checkout = CreateTemporaryDirectory();
        var output = CreateTemporaryDirectory();
        await WriteReportAsync(checkout, "Sample_run-1", """{ "schemaVersion": "1.0" }""");
        await File.WriteAllTextAsync(
            Path.Combine(output, CollectMutationTestingResultsService.SavedReportsFolder), "a file in the way");
        var service = new CollectMutationTestingResultsService(
            CreateContext(checkout, Path.Combine(output, "analysis.db")));

        var (reports, _) = await service.CollectAsync("run-1", ["Sample_run-1"]);

        Assert.Null(Assert.Single(reports).SavedReportPath);
    }

    /// <summary>
    /// Verifies that missing mutation reports are skipped without failing collection.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task CollectAsync_WithMissingMutationReport_ReturnsEmptyResults()
    {
        // Arrange
        var projectDirectory = CreateTemporaryDirectory();
        var service = new CollectMutationTestingResultsService(CreateContext(projectDirectory));

        // Act
        var (reports, raw) = await service.CollectAsync("run-1", ["Missing_run-1"]);

        // Assert
        Assert.Empty(reports);
        Assert.Equal(string.Empty, raw);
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
    }

    private static ProjectContext CreateContext(string projectDirectory, string? databasePath = null)
    {
        return new ProjectContext(new ProjectModel(directoryPath: projectDirectory, databasePath: databasePath));
    }

    private static async Task WriteReportAsync(string checkout, string folder, string json)
    {
        var reports = Directory.CreateDirectory(Path.Combine(checkout, "mutation", folder, "reports")).FullName;
        await File.WriteAllTextAsync(Path.Combine(reports, "mutation-report.json"), json);
    }

    private string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "TestMap.UnitTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        _directoriesToDelete.Add(path);
        return path;
    }
}
