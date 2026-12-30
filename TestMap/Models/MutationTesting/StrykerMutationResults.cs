using System.Text.Json.Serialization;

namespace TestMap.Models.MutationTesting;

public class StrykerMutationResults
{
    public Dictionary<string, StrykerFileResult> files { get; set; } = new();
    /// <summary>Null in reports of older versions of Stryker.</summary>
    public Dictionary<string, StrykerTestFile>? testFiles { get; set; }
    public string projectRoot { get; set; } = string.Empty;
    public string schemaVersion { get; set; } = string.Empty;

    /// <summary>
    /// Where TestMap keeps the report, from the folder of the database. Null when it couldn't be saved.
    /// </summary>
    [JsonIgnore] public string? SavedReportPath { get; set; }

    /// <summary>
    /// Whether Stryker ran all tests that reach a mutant, also after one had failed. Its report doesn't say.
    /// </summary>
    [JsonIgnore] public bool RanAllTests { get; set; }
}