using System.Text.Json.Serialization;

namespace TestMap.Models.MutationTesting;

public class StrykerMutationResults
{
    public Dictionary<string, StrykerFileResult> files { get; set; } = new();
    public string projectRoot { get; set; } = string.Empty;
    public string schemaVersion { get; set; } = string.Empty;

    /// <summary>
    /// Where TestMap keeps the report, from the folder of the database. Null when it couldn't be saved.
    /// </summary>
    [JsonIgnore] public string? SavedReportPath { get; set; }
}