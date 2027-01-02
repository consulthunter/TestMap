using System.Text.Json;
using TestMap.Generation.Editing;
using TestMap.Models.Generation;

namespace TestMap.Generation.Execution;

/// <summary>Reads the JSON that a prompt asks a model for.</summary>
internal static class PatchReader
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    /// <returns>Null when the answer holds no such JSON, or no test in it.</returns>
    public static BasicExtensionPatch? TryRead(string answer)
    {
        return TryRead<BasicExtensionPatch>(answer, x => !string.IsNullOrWhiteSpace(x.TestMethod));
    }

    /// <returns>Null when the answer holds no such JSON, or doesn't say which tests take the place of the group.</returns>
    public static TestGroupPatch? TryReadGroup(string answer)
    {
        return TryRead<TestGroupPatch>(answer, x => x.Tests != null);
    }

    private static T? TryRead<T>(string answer, Func<T, bool> isWhole) where T : class
    {
        // The JSON can have a fence or a sentence around it, and the sentence can have braces too.
        return answer.Split("```").Prepend(answer).Select(x => TryParse(x, isWhole)).FirstOrDefault(x => x != null);
    }

    private static T? TryParse<T>(string text, Func<T, bool> isWhole) where T : class
    {
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end < start) return null;

        try
        {
            var patch = JsonSerializer.Deserialize<T>(text[start..(end + 1)], Options);
            return patch != null && isWhole(patch) ? patch : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
