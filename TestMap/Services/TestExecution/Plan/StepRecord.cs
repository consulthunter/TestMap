using System.Text.Json;

namespace TestMap.Services.TestExecution.Plan;

/// <summary>
/// What <c>run.py</c> wrote down about a step. Other people's code ran in the same container, so a path in it is only
/// taken when it stays in the repository.
/// </summary>
public sealed record StepRecord(string Step, int ExitCode, IReadOnlyList<CommandRecord> Commands)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    /// <summary>The commands that the time limit ended.</summary>
    public IEnumerable<CommandRecord> TimedOut => Commands.Where(x => x.TimedOut);

    public static string FileName(string step)
    {
        return $"{step}.json";
    }

    public static StepRecord Read(string json)
    {
        try
        {
            var record = JsonSerializer.Deserialize<StepRecord>(json, Json) ?? throw new JsonException("It is empty.");
            return record with
            {
                Commands = record.Commands
                    .Select(x => x with { Results = Inside(x.Results), Inputs = Inside(x.Inputs) })
                    .ToList()
            };
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"The record of a step can't be read: {ex.Message}", ex);
        }
    }

    private static List<string> Inside(IEnumerable<string> paths)
    {
        return paths
            .Where(x => x.Length > 0 && x.IndexOfAny(['\\', ':', '\0']) < 0 &&
                        x.Split('/').All(part => part is not ("" or "." or "..")))
            .ToList();
    }
}

/// <param name="Command">As it ran, with the files in it.</param>
/// <param name="Inputs">Those files, from the top of the repository.</param>
/// <param name="Results">The files it wrote, of those that the plan asks for.</param>
public sealed record CommandRecord(
    string Name,
    IReadOnlyList<string> Command,
    IReadOnlyList<string> Inputs,
    string Started,
    double Seconds,
    int ExitCode,
    bool TimedOut,
    string Log,
    IReadOnlyList<string> Results);
