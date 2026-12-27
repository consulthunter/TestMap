using System.Text.Json;

namespace TestMap.Models.Experiment;

/// <summary>
/// How the prompt of an attempt said the method under test can be reached. Saved with the attempt, because the
/// result file is written from the database when a run is resumed.
/// </summary>
public sealed record AttemptAccessPath(
    string Visibility,
    string Strategy,
    string PathMemberIds,
    int MappingCount,
    int SetupBindingCount)
{
    /// <summary>An attempt whose prompt held no such information.</summary>
    public static AttemptAccessPath Empty { get; } = new(string.Empty, string.Empty, string.Empty, 0, 0);

    public string ToJson()
    {
        return JsonSerializer.Serialize(this);
    }

    public static AttemptAccessPath FromJson(string? json)
    {
        return string.IsNullOrWhiteSpace(json)
            ? Empty
            : JsonSerializer.Deserialize<AttemptAccessPath>(json) ?? Empty;
    }
}
