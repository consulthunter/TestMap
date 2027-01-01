using System.Text.Json;

namespace TestMap.Generation.ModelCalls;

/// <summary>
/// Reads how many tokens an answer took while it passes by, in pieces of any size. It knows the answers of OpenAI's two
/// interfaces and of servers that copy them, of Anthropic and of Ollama, whole or as a stream.
/// </summary>
public sealed class ModelUsageReader
{
    /// <summary>An answer, or one event of a stream, that is longer than this has no readable usage.</summary>
    private const int LongestPart = 32 * 1024 * 1024;

    private readonly MemoryStream _part = new();
    private bool _isTooLong;
    private bool _isWhole;
    private long? _input;
    private long? _output;

    public void Read(ReadOnlySpan<byte> bytes)
    {
        // A stream has one event in each line.
        while (!_isWhole && bytes.IndexOf((byte)'\n') is var end and >= 0)
        {
            Keep(bytes[..(end + 1)]);
            bytes = bytes[(end + 1)..];
            TakePart();
            if (!_isWhole) _part.SetLength(0);
        }

        Keep(bytes);
    }

    /// <summary>What the answer took, once all of it was read. Null when it didn't say.</summary>
    public ModelUsage? Finish()
    {
        TakePart();
        return _input is { } input && _output is { } output ? new ModelUsage(input, output) : null;
    }

    private void Keep(ReadOnlySpan<byte> bytes)
    {
        if (_part.Length + bytes.Length > LongestPart) _isTooLong = true;
        else _part.Write(bytes);
    }

    private void TakePart()
    {
        if (_isTooLong) return;
        var part = _part.GetBuffer().AsSpan(0, (int)_part.Length).Trim("\uFEFF \t\r\n"u8);
        var isEvent = part.StartsWith("data:"u8);
        if (isEvent) part = part["data:"u8.Length..];
        try
        {
            using var document = JsonDocument.Parse(part.ToArray());
            Take(document.RootElement);
        }
        catch (JsonException)
        {
            // An answer that isn't a stream can have lines too. Then the first one isn't JSON by itself, and all is kept.
            _isWhole = !isEvent && part.Length > 0 && part[0] == '{';
        }
    }

    private void Take(JsonElement answer)
    {
        if (answer.ValueKind != JsonValueKind.Object) return;
        // OpenAI's responses and Anthropic's messages are inside an event when they come as a stream.
        foreach (var name in new[] { "response", "message" })
            if (answer.TryGetProperty(name, out var inner) && inner.ValueKind == JsonValueKind.Object)
                Take(inner);

        if (Number(answer, "prompt_eval_count") is { } evaluated) _input = evaluated;
        if (Number(answer, "eval_count") is { } written) _output = written;
        if (!answer.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object) return;

        // Only Anthropic counts what was cached beside the input, and not in it.
        var input = Number(usage, "prompt_tokens") ?? Number(usage, "input_tokens");
        var cached = (Number(usage, "cache_creation_input_tokens") ?? 0) + (Number(usage, "cache_read_input_tokens") ?? 0);
        // Later events of one answer repeat a number with its newest value, and can leave it out or say zero.
        if (input + cached is { } all) _input = Math.Max(_input ?? 0, all);
        if ((Number(usage, "completion_tokens") ?? Number(usage, "output_tokens")) is { } output)
            _output = Math.Max(_output ?? 0, output);
    }

    private static long? Number(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
               value.TryGetInt64(out var number) && number >= 0
            ? number
            : null;
    }
}
