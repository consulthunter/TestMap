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
        // The JSON can have a fence or a sentence around it, and the sentence can have braces too.
        return answer.Split("```").Prepend(answer).Select(TryParse).FirstOrDefault(x => x != null);
    }

    private static BasicExtensionPatch? TryParse(string text)
    {
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end < start) return null;

        try
        {
            var patch = JsonSerializer.Deserialize<BasicExtensionPatch>(text[start..(end + 1)], Options);
            return string.IsNullOrWhiteSpace(patch?.TestMethod) ? null : patch;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
