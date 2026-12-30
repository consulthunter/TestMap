using System.Text;
using System.Text.Json;
using TestMap.Models.AgentTools;

namespace TestMap.Services.AgentTools;

/// <summary>
/// Reads from the files of an attempt what the agent was asked and what it did. The logs of Claude Code, Codex, Gemini
/// CLI and mini-swe-agent have the steps. For other agents only the prompt is known. A line that can't be read is left
/// out, because the log belongs to the agent and may change with its version.
/// </summary>
public static class AgentLogSteps
{
    /// <summary>Longer texts are cut. The whole log stays in the folder of the attempt.</summary>
    public const int MaxTextLength = 10_000;

    public static IReadOnlyList<ToolStep> Read(string artifactPath, string toolFamily)
    {
        var log = new Log();
        if (string.IsNullOrWhiteSpace(artifactPath) || !Directory.Exists(artifactPath)) return log.Steps;

        var promptPath = Path.Combine(artifactPath, "prompt.md");
        if (File.Exists(promptPath)) log.Add("prompt", File.ReadAllText(promptPath), null);

        try
        {
            switch (toolFamily.Trim().ToLowerInvariant())
            {
                case "claude":
                    ReadLines(Path.Combine(artifactPath, "claude.events.jsonl"), line => ReadClaude(line, log));
                    break;
                case "codex":
                    ReadLines(Path.Combine(artifactPath, "codex.events.jsonl"), line => ReadCodex(line, log));
                    break;
                case "gemini":
                    ReadLines(Path.Combine(artifactPath, "gemini.events.jsonl"), line => ReadGemini(line, log));
                    break;
                case "mini-swe-agent":
                    ReadMiniSwe(Path.Combine(artifactPath, "mini-swe-agent-trajectory.json"), log);
                    break;
            }
        }
        catch (IOException)
        {
            // What was read so far still says what the agent did.
        }

        return log.Steps;
    }

    private static void ReadLines(string path, Action<JsonElement> read)
    {
        if (!File.Exists(path)) return;
        foreach (var line in File.ReadLines(path))
            try
            {
                using var document = JsonDocument.Parse(line);
                if (document.RootElement.ValueKind == JsonValueKind.Object) read(document.RootElement);
            }
            catch (JsonException)
            {
                // Not a line of the log, or one that was cut off when the agent was stopped.
            }
    }

    private static void ReadClaude(JsonElement line, Log log)
    {
        var type = Text(line, "type");
        if (type is not ("assistant" or "user") || !TryGet(line, "message", out var message)) return;
        foreach (var part in Items(message, "content"))
            switch (Text(part, "type"))
            {
                case "text" when type == "assistant":
                    log.Add("message", null, Text(part, "text"));
                    break;
                case "thinking":
                    log.Add("reasoning", null, Text(part, "thinking"));
                    break;
                case "tool_use":
                    log.Call(Text(part, "id"), Text(part, "name"), Text(part, "input"));
                    break;
                case "tool_result":
                    log.Answer(Text(part, "tool_use_id"), Text(part, "content"), !IsTrue(part, "is_error"));
                    break;
            }
    }

    private static void ReadCodex(JsonElement line, Log log)
    {
        if (Text(line, "type") != "item.completed" || !TryGet(line, "item", out var item)) return;
        var succeeded = Text(item, "status") is not ("failed" or "declined");
        var type = Text(item, "type");
        switch (type)
        {
            case "agent_message":
                log.Add("message", null, Text(item, "text"));
                break;
            case "reasoning":
                log.Add(type, null, Text(item, "text"));
                break;
            case "command_execution":
                log.Add(type, Text(item, "command"), Text(item, "aggregated_output"), succeeded);
                break;
            case "file_change":
                log.Add(type, Text(item, "changes"), null, succeeded);
                break;
            case "mcp_tool_call":
                log.Add(Text(item, "tool") ?? type, Text(item, "arguments"), Text(item, "result") ?? Text(item, "error"),
                    succeeded);
                break;
            case "web_search":
                log.Add(type, Text(item, "query"), null);
                break;
        }
    }

    private static void ReadGemini(JsonElement line, Log log)
    {
        switch (Text(line, "type"))
        {
            case "message" when Text(line, "role") == "assistant":
                log.AddText(Text(line, "content"), IsTrue(line, "delta"));
                break;
            case "tool_use":
                log.Call(Text(line, "tool_id"), Text(line, "tool_name"), Text(line, "parameters"));
                break;
            case "tool_result":
                log.Answer(Text(line, "tool_id"), Text(line, "output") ?? Text(line, "error"),
                    Text(line, "status") != "error");
                break;
        }
    }

    private static void ReadMiniSwe(string path, Log log)
    {
        if (!File.Exists(path)) return;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            // What comes before its first answer is the prompt, which the first step has.
            foreach (var message in Items(document.RootElement, "messages")
                         .SkipWhile(x => Text(x, "role") != "assistant"))
                if (Text(message, "role") == "assistant")
                {
                    log.Add("message", null, Text(message, "content"));
                    foreach (var call in Items(message, "tool_calls"))
                        if (TryGet(call, "function", out var function))
                            log.Call(Text(call, "id"), Text(function, "name"), Text(function, "arguments"));
                }
                else
                {
                    log.Answer(Text(message, "tool_call_id"), Text(message, "content"), true);
                }
        }
        catch (JsonException)
        {
            // The agent was stopped while it wrote the file.
        }
    }

    private static bool TryGet(JsonElement element, string name, out JsonElement value)
    {
        value = default;
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value);
    }

    private static IEnumerable<JsonElement> Items(JsonElement element, string name)
    {
        return TryGet(element, name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray()
            : [];
    }

    private static bool IsTrue(JsonElement element, string name)
    {
        return TryGet(element, name, out var value) && value.ValueKind == JsonValueKind.True;
    }

    /// <summary>A text as it is, the texts of a list of parts together, and anything else as JSON.</summary>
    private static string? Text(JsonElement element, string name)
    {
        if (!TryGet(element, name, out var value)) return null;
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                return value.GetString();
            case JsonValueKind.Null:
                return null;
            case JsonValueKind.Array when value.GetArrayLength() > 0 &&
                                          value.EnumerateArray().All(x => TryGet(x, "text", out _)):
                return string.Join("\n", value.EnumerateArray().Select(x => Text(x, "text")));
            default:
                return value.GetRawText();
        }
    }

    private sealed class Log
    {
        private readonly List<ToolStep> _steps = [];
        private readonly Dictionary<string, int> _calls = new();
        private StringBuilder? _text;

        public IReadOnlyList<ToolStep> Steps
        {
            get
            {
                EndText();
                return _steps;
            }
        }

        public void Add(string name, string? prompt, string? response, bool success = true)
        {
            EndText();
            if (!string.IsNullOrWhiteSpace(prompt) || !string.IsNullOrWhiteSpace(response))
                _steps.Add(new ToolStep(name, Cut(prompt), Cut(response), success));
        }

        /// <summary>Adds a text that may come in pieces.</summary>
        public void AddText(string? text, bool isPiece)
        {
            if (!isPiece) EndText();
            (_text ??= new StringBuilder()).Append(text);
        }

        /// <summary>Adds the use of a tool. It has not succeeded before its answer is there.</summary>
        public void Call(string? id, string? tool, string? input)
        {
            EndText();
            if (id != null) _calls[id] = _steps.Count;
            _steps.Add(new ToolStep(tool ?? "tool", Cut(input), null, false));
        }

        public void Answer(string? id, string? answer, bool success)
        {
            EndText();
            if (id != null && _calls.Remove(id, out var index))
                _steps[index] = _steps[index] with { Response = Cut(answer), Success = success };
            else
                Add("tool", null, answer, success);
        }

        private void EndText()
        {
            if (_text is not { } text) return;
            _text = null;
            Add("message", null, text.ToString());
        }

        private static string? Cut(string? text)
        {
            return text is { Length: > MaxTextLength }
                ? text[..MaxTextLength] + $"\n[{text.Length - MaxTextLength} more characters are in the log]"
                : text;
        }
    }
}
