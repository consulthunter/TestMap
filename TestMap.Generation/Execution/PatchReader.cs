using System.Text.Json;
using TestMap.Models.Generation;

namespace TestMap.Generation.Execution;

/// <summary>Reads the JSON that a prompt asks a model for.</summary>
internal static class PatchReader
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    /// <returns>Null when the answer holds no such JSON, or no test in it.</returns>
    public static BasicExtensionPatch? TryRead(string answer)
    {
        // The JSON can have a fence or a sentence around it.
        var start = answer.IndexOf('{');
        var end = answer.LastIndexOf('}');
        if (start < 0 || end < start) return null;

        try
        {
            var patch = JsonSerializer.Deserialize<BasicExtensionPatch>(answer[start..(end + 1)], Options);
            return string.IsNullOrWhiteSpace(patch?.TestMethod) ? null : patch;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
