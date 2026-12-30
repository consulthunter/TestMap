using System.IO.Compression;
using System.Text.Json;
using TestMap.App;
using TestMap.Models.Results;

namespace TestMap.Services.TestExecution.Collection;

public class CollectMutationTestingResultsService(ProjectContext context)
{
    /// <summary>The folder for Stryker's reports, beside the database.</summary>
    public const string SavedReportsFolder = "mutation-reports";

    /// <param name="runId">The run of tests that the reports belong to.</param>
    /// <param name="folders">The folder of each report, in <c>mutation/</c>.</param>
    public async Task<(List<StrykerMutationResults> Reports, string Raw)> CollectAsync(
        string runId, IReadOnlyList<string> folders)
    {
        var reports = new List<StrykerMutationResults>();
        var rawReports = new List<string>();

        foreach (var reportDir in folders)
        {
            var reportPath = Path.Combine(
                context.Project.DirectoryPath!,
                "mutation",
                reportDir,
                "reports",
                "mutation-report.json");

            try
            {
                if (!File.Exists(reportPath))
                {
                    context.Project.Logger?.Warning($"Mutation report not found: {reportPath}");
                    continue;
                }

                var json = await File.ReadAllTextAsync(reportPath);
                var result = JsonSerializer.Deserialize<StrykerMutationResults>(json);

                if (result != null)
                {
                    // Every run of the plan has --disable-bail.
                    result.RanAllTests = true;
                    result.SavedReportPath = await SaveReportAsync(reportPath, runId, reportDir);
                    reports.Add(result);
                    rawReports.Add(json);
                }

                context.Project.Logger?.Information($"Mutation report loaded successfully from {reportPath}.");
            }
            catch (Exception ex)
            {
                context.Project.Logger?.Error($"Error loading mutation report '{reportPath}': {ex.Message}");
            }
        }

        return (reports, string.Join(Environment.NewLine, rawReports));
    }

    /// <summary>
    /// Keeps Stryker's report as it is, compressed. The mutants in it are in the database, so when this fails the
    /// measurement still counts.
    /// </summary>
    /// <returns>The path from the folder of the database, with <c>/</c>, or null when it wasn't saved.</returns>
    private async Task<string?> SaveReportAsync(string reportPath, string runId, string reportDir)
    {
        var databaseFolder = Path.GetDirectoryName(context.Project.DatabasePath);
        if (string.IsNullOrEmpty(databaseFolder)) return null;

        var savedPath = string.Join('/', SavedReportsFolder, runId, reportDir + ".json.gz");
        var target = Path.Combine(databaseFolder, savedPath);
        var unfinished = target + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using (var report = File.OpenRead(reportPath))
            await using (var file = File.Create(unfinished))
            await using (var compressed = new GZipStream(file, CompressionLevel.Optimal))
                await report.CopyToAsync(compressed);
            File.Move(unfinished, target, true);
            return savedPath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Project.Logger?.Warning($"Stryker's report couldn't be saved to '{target}': {ex.Message}");
            return null;
        }
    }
}
