using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TestMap.Services.TestExecution.Plan;

/// <summary>
/// What a container is told to run: for each step its commands in order. TestMap writes it before anything runs, and
/// <c>run.py</c> beside it runs one step at a time and decides nothing.
/// </summary>
/// <param name="Project">The top of the repository in the container.</param>
public sealed record RunPlan(string Project, IReadOnlyDictionary<string, IReadOnlyList<PlanCommand>> Steps)
{
    public const string FileName = "plan.json";

    /// <summary>Raise it together with the one in <c>run.py</c>, which refuses any other.</summary>
    [JsonPropertyOrder(-1)]
    public int Version { get; } = 1;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        // No page shows this, and a path should stay readable.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public IReadOnlyList<PlanCommand> Commands(string step)
    {
        return Steps.GetValueOrDefault(step) ?? [];
    }

    public string ToJson()
    {
        return JsonSerializer.Serialize(this, Json).ReplaceLineEndings("\n") + "\n";
    }
}

/// <param name="Name">Its own within the plan. Its log is called the same.</param>
/// <param name="Folder">Where it starts, from the top of the repository.</param>
/// <param name="LimitMinutes">After this, the command and everything it started is ended.</param>
/// <param name="Results">Patterns for the files it should leave, from the top of the repository.</param>
public sealed record PlanCommand(
    string Name,
    IReadOnlyList<PlanArgument> Command,
    string Folder,
    int LimitMinutes,
    IReadOnlyList<string> Results);

/// <summary>A word of a command, or the files that match a pattern when the command starts.</summary>
[JsonConverter(typeof(Converter))]
public sealed record PlanArgument(string? Word, IReadOnlyList<string>? Files)
{
    public static implicit operator PlanArgument(string word)
    {
        return new PlanArgument(word, null);
    }

    /// <summary>Each different file once: test tools leave a second copy of a coverage file.</summary>
    public static PlanArgument EachFile(params string[] patterns)
    {
        return new PlanArgument(null, patterns);
    }

    public override string ToString()
    {
        return Word ?? $"<{string.Join(' ', Files!)}>";
    }

    private sealed class Converter : JsonConverter<PlanArgument>
    {
        public override PlanArgument Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            throw new NotSupportedException("TestMap only writes plans.");
        }

        public override void Write(Utf8JsonWriter writer, PlanArgument value, JsonSerializerOptions options)
        {
            if (value.Word != null)
            {
                writer.WriteStringValue(value.Word);
                return;
            }

            writer.WriteStartObject();
            writer.WritePropertyName("files");
            JsonSerializer.Serialize(writer, value.Files, options);
            writer.WriteEndObject();
        }
    }
}

/// <summary>The names of the steps.</summary>
public static class PlanSteps
{
    public const string Build = "build";
    public const string Tests = "tests";

    /// <summary>The tests again with the other coverage tool. Only for a command that left no coverage.</summary>
    public const string TestsOther = "tests-other";

    public const string Merge = "merge";
    public const string Mutation = "mutation";
}
