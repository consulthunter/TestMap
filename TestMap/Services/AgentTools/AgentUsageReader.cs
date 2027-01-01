using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TestMap.Services.AgentTools;

/// <summary>The tokens that an agent's own log names.</summary>
/// <param name="Source">Where in the log.</param>
internal sealed record AgentUsage(int? InputTokens, int? OutputTokens, string Source);

/// <summary>Reads what an agent says about itself in the files it left: its tokens, and the model that answered.</summary>
internal static class AgentUsageReader
{
    internal static AgentUsage? Read(string artifactPath, string toolFamily)
    {
        if (string.IsNullOrWhiteSpace(artifactPath) || !Directory.Exists(artifactPath))
            return null;

        var preferred = Path.Combine(artifactPath, $"{toolFamily}.events.jsonl");
        var files = File.Exists(preferred)
            ? [preferred]
            : Directory.GetFiles(artifactPath, "*.events.jsonl")
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ToArray();

        AgentUsage? latest = null;
        foreach (var file in files)
        foreach (var line in File.ReadLines(file))
        {
            var parsed = TryParseUsageLine(line, Path.GetFileName(file));
            if (parsed != null)
                latest = parsed;
        }

        if (latest == null && toolFamily.Equals("gemini", StringComparison.OrdinalIgnoreCase))
        {
            var jsonPath = Path.Combine(artifactPath, "gemini.json");
            if (File.Exists(jsonPath))
                latest = TryParseUsageLine(File.ReadAllText(jsonPath), Path.GetFileName(jsonPath));
        }

        return latest
               ?? ExtractOpenHandsPersistedUsage(artifactPath)
               ?? ExtractMiniSweTrajectoryUsage(artifactPath, toolFamily)
               ?? ExtractCopilotUsage(artifactPath, toolFamily)
               ?? ExtractAiderStdoutUsage(artifactPath, toolFamily);
    }

    private static AgentUsage? ExtractOpenHandsPersistedUsage(string artifactPath)
    {
        AgentUsage? latest = null;
        foreach (var file in Directory.EnumerateFiles(artifactPath, "base_state.json", SearchOption.AllDirectories)
                     .OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var source = Path.GetRelativePath(artifactPath, file);
                var parsed = TryParseOpenHandsPersistedUsage(doc.RootElement, source);
                // The CLI writes base_state.json when the conversation starts and refreshes it as
                // it runs. A run killed at the timeout can leave only that initial all-zero
                // snapshot, which is not a measurement of the run.
                if (parsed != null && (parsed.InputTokens ?? 0) + (parsed.OutputTokens ?? 0) > 0)
                    latest = parsed;
            }
            catch (JsonException)
            {
            }
            catch (IOException)
            {
            }
        }

        return latest;
    }

    internal static AgentUsage? TryParseUsageLine(string line, string sourceFile)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;

        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeElement) ||
                typeElement.ValueKind != JsonValueKind.String)
                return null;

            var type = typeElement.GetString() ?? string.Empty;
            return type switch
            {
                "turn.completed" when TryGetObject(root, "usage", out var usage) =>
                    TryParseCodexUsage(usage, sourceFile),
                "result" when TryGetObject(root, "usage", out var usage) =>
                    TryParseClaudeUsage(usage, sourceFile),
                "result" when TryGetObject(root, "stats", out var stats) =>
                    TryParseGeminiUsage(stats, sourceFile),
                _ => null
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static AgentUsage? TryParseCodexUsage(JsonElement usage, string sourceFile)
    {
        var inputTokens = ReadInt(usage, "input_tokens");
        var outputTokens = ReadInt(usage, "output_tokens");
        if (!inputTokens.HasValue && !outputTokens.HasValue)
            return null;

        return new AgentUsage(
            inputTokens,
            outputTokens,
            $"{sourceFile}:turn.completed");
    }

    private static AgentUsage? TryParseClaudeUsage(JsonElement usage, string sourceFile)
    {
        var inputTokens = Sum(
            ReadInt(usage, "input_tokens"),
            ReadInt(usage, "cache_creation_input_tokens"),
            ReadInt(usage, "cache_read_input_tokens"));
        var outputTokens = ReadInt(usage, "output_tokens");
        if (!inputTokens.HasValue && !outputTokens.HasValue)
            return null;

        return new AgentUsage(
            inputTokens,
            outputTokens,
            $"{sourceFile}:result");
    }

    private static AgentUsage? TryParseGeminiUsage(JsonElement stats, string sourceFile)
    {
        var directInput = ReadInt(stats, "input_tokens");
        var directTotal = ReadInt(stats, "total_tokens");
        var directOutput = directTotal.HasValue && directInput.HasValue
            ? Math.Max(0, directTotal.Value - directInput.Value)
            : ReadInt(stats, "output_tokens");
        if (directInput.HasValue || directOutput.HasValue)
        {
            return new AgentUsage(
                directInput,
                directOutput,
                $"{sourceFile}:result.stats");
        }

        if (!TryGetObject(stats, "models", out var models))
            return null;

        long inputTokens = 0;
        long outputTokens = 0;
        var any = false;

        foreach (var model in models.EnumerateObject())
        {
            if (!TryGetObject(model.Value, "tokens", out var tokens))
                continue;

            var prompt = ReadInt(tokens, "prompt");
            var total = ReadInt(tokens, "total");
            var candidates = ReadInt(tokens, "candidates");
            var thoughts = ReadInt(tokens, "thoughts");
            var tool = ReadInt(tokens, "tool");

            if (prompt.HasValue)
            {
                inputTokens += prompt.Value;
                any = true;
            }

            var output = total.HasValue && prompt.HasValue
                ? Math.Max(0, total.Value - prompt.Value)
                : Sum(candidates, thoughts, tool);
            if (output.HasValue)
            {
                outputTokens += output.Value;
                any = true;
            }
        }

        if (!any) return null;

        return new AgentUsage(
            ClampToInt(inputTokens),
            ClampToInt(outputTokens),
            $"{sourceFile}:result.stats.models");
    }

    private static AgentUsage? TryParseOpenHandsPersistedUsage(JsonElement root, string sourceFile)
    {
        if (TryFindObjectProperty(root, "usage_to_metrics", out var usageToMetrics))
            return TryParseOpenHandsUsageToMetrics(usageToMetrics, sourceFile);

        if (TryFindObjectProperty(root, "accumulated_token_usage", out var usage))
            return TryParseOpenHandsTokenUsage(usage, sourceFile);

        return null;
    }

    private static AgentUsage? TryParseOpenHandsUsageToMetrics(JsonElement usageToMetrics, string sourceFile)
    {
        long inputTokens = 0;
        long outputTokens = 0;
        var any = false;

        foreach (var metric in usageToMetrics.EnumerateObject())
        {
            if (!TryGetObject(metric.Value, "accumulated_token_usage", out var usage))
                continue;

            var parsed = TryParseOpenHandsTokenUsage(usage, sourceFile);
            if (parsed == null)
                continue;

            if (parsed.InputTokens.HasValue)
            {
                inputTokens += parsed.InputTokens.Value;
                any = true;
            }

            if (parsed.OutputTokens.HasValue)
            {
                outputTokens += parsed.OutputTokens.Value;
                any = true;
            }
        }

        if (!any) return null;

        return new AgentUsage(
            ClampToInt(inputTokens),
            ClampToInt(outputTokens),
            $"{sourceFile}:stats.usage_to_metrics");
    }

    private static AgentUsage? TryParseOpenHandsTokenUsage(JsonElement usage, string sourceFile)
    {
        // The SDK copies litellm's prompt/completion counts, which already include cache
        // reads/writes and reasoning. Those fields are breakdowns and must not be added on top.
        var inputTokens = ReadInt(usage, "prompt_tokens") ?? ReadInt(usage, "input_tokens");
        var outputTokens = ReadInt(usage, "completion_tokens") ?? ReadInt(usage, "output_tokens");
        if (!inputTokens.HasValue && !outputTokens.HasValue)
            return null;

        return new AgentUsage(
            inputTokens,
            outputTokens,
            $"{sourceFile}:accumulated_token_usage");
    }

    private static AgentUsage? ExtractMiniSweTrajectoryUsage(string artifactPath, string toolFamily)
    {
        if (!toolFamily.Equals("mini-swe-agent", StringComparison.OrdinalIgnoreCase))
            return null;

        var trajectoryPath = Path.Combine(artifactPath, "mini-swe-agent-trajectory.json");
        if (!File.Exists(trajectoryPath))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(trajectoryPath));
            return TryParseMiniSweTrajectoryUsage(
                doc.RootElement,
                Path.GetFileName(trajectoryPath));
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static AgentUsage? TryParseMiniSweTrajectoryUsage(JsonElement root, string sourceFile)
    {
        long inputTokens = 0;
        long outputTokens = 0;
        var any = false;

        // mini-swe-agent-1.1 trajectories keep each model response on its assistant
        // message: messages[].extra.response.usage. prompt_tokens already includes cache.
        if (!root.TryGetProperty("messages", out var messages) ||
            messages.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var message in messages.EnumerateArray())
        {
            if (!TryGetObject(message, "extra", out var extra) ||
                !TryGetObject(extra, "response", out var response) ||
                !TryGetObject(response, "usage", out var usage))
                continue;
            var promptTokens = ReadInt(usage, "prompt_tokens") ?? ReadInt(usage, "input_tokens");
            var completionTokens = ReadInt(usage, "completion_tokens") ?? ReadInt(usage, "output_tokens");

            if (promptTokens.HasValue)
            {
                inputTokens += promptTokens.Value;
                any = true;
            }

            if (completionTokens.HasValue)
            {
                outputTokens += completionTokens.Value;
                any = true;
            }
        }

        if (!any) return null;

        return new AgentUsage(
            ClampToInt(inputTokens),
            ClampToInt(outputTokens),
            $"{sourceFile}:usage");
    }

    private static AgentUsage? ExtractAiderStdoutUsage(string artifactPath, string toolFamily)
    {
        if (!toolFamily.Equals("aider", StringComparison.OrdinalIgnoreCase))
            return null;

        var stdoutPath = Path.Combine(artifactPath, "aider.stdout.log");
        if (!File.Exists(stdoutPath))
            return null;

        // Aider prints one "Tokens:" line per LLM request (a later line can report fewer received
        // tokens than an earlier one), so the attempt's usage is their sum.
        long? inputTokens = null;
        long? outputTokens = null;
        foreach (var line in File.ReadLines(stdoutPath))
        {
            var parsed = TryParseAiderTokenLine(line, Path.GetFileName(stdoutPath));
            if (parsed == null)
                continue;

            if (parsed.InputTokens.HasValue)
                inputTokens = (inputTokens ?? 0) + parsed.InputTokens.Value;
            if (parsed.OutputTokens.HasValue)
                outputTokens = (outputTokens ?? 0) + parsed.OutputTokens.Value;
        }

        if (!inputTokens.HasValue && !outputTokens.HasValue)
            return null;

        return new AgentUsage(
            inputTokens.HasValue ? ClampToInt(inputTokens.Value) : null,
            outputTokens.HasValue ? ClampToInt(outputTokens.Value) : null,
            $"{Path.GetFileName(stdoutPath)}:tokens-line");
    }

    private static AgentUsage? TryParseAiderTokenLine(string line, string sourceFile)
    {
        var match = Regex.Match(
            line,
            @"Tokens:\s*(?<sent>[\d.,]+)\s*(?<sentSuffix>[kKmM]?)\s+sent,\s*(?<received>[\d.,]+)\s*(?<receivedSuffix>[kKmM]?)\s+received",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        if (!match.Success)
            return null;

        var inputTokens = ParseScaledTokenCount(
            match.Groups["sent"].Value,
            match.Groups["sentSuffix"].Value);
        var outputTokens = ParseScaledTokenCount(
            match.Groups["received"].Value,
            match.Groups["receivedSuffix"].Value);
        if (!inputTokens.HasValue && !outputTokens.HasValue)
            return null;

        return new AgentUsage(
            inputTokens,
            outputTokens,
            $"{sourceFile}:tokens-line");
    }

    /// <summary>
    /// Reads the model the tool actually served from its telemetry, so an attempt records what ran
    /// rather than what was requested. Copilot can substitute a model without failing the run
    /// (quota fallback, retired id), and a configured value alone would misattribute those attempts.
    /// Returns null when the tool emits no model telemetry, and then only the configured model is known.
    /// </summary>
    internal static string? ReadModel(string artifactPath, string toolFamily)
    {
        if (!toolFamily.Equals("copilot", StringComparison.OrdinalIgnoreCase))
            return null;

        var otelPath = Path.Combine(artifactPath, "copilot-otel.jsonl");
        if (!File.Exists(otelPath))
            return null;

        string? latest = null;
        try
        {
            foreach (var line in File.ReadLines(otelPath))
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                using var doc = JsonDocument.Parse(line);
                var model = TryReadCopilotSpanModel(doc.RootElement);
                if (!string.IsNullOrWhiteSpace(model))
                    latest = model;
            }
        }
        catch (JsonException)
        {
            return latest;
        }
        catch (IOException)
        {
            return latest;
        }

        return latest;
    }

    private static string? TryReadCopilotSpanModel(JsonElement root)
    {
        string? found = null;
        foreach (var obj in EnumerateObjects(root))
        {
            if (!TryReadString(obj, "type", out var type) ||
                !type.Equals("span", StringComparison.OrdinalIgnoreCase) ||
                !TryReadString(obj, "name", out var name) ||
                !name.StartsWith("chat ", StringComparison.OrdinalIgnoreCase))
                continue;

            // Response model first: it is what the server actually billed. The span name
            // ("chat <model>") is the last resort for exports without gen_ai model attributes.
            if (TryReadAttributeString(obj, "gen_ai.response.model", out var responseModel) &&
                !string.IsNullOrWhiteSpace(responseModel))
                found = Truncate(responseModel.Trim());
            else if (TryReadAttributeString(obj, "gen_ai.request.model", out var requestModel) &&
                     !string.IsNullOrWhiteSpace(requestModel))
                found = Truncate(requestModel.Trim());
            else
            {
                var spanModel = name["chat ".Length..].Trim();
                if (spanModel.Length > 0)
                    found = Truncate(spanModel);
            }
        }

        return found;
    }

    private static string Truncate(string value)
    {
        // The database has 200 characters for it.
        return value.Length <= 200 ? value : value[..200];
    }

    private static AgentUsage? ExtractCopilotUsage(string artifactPath, string toolFamily)
    {
        if (!toolFamily.Equals("copilot", StringComparison.OrdinalIgnoreCase))
            return null;

        return ExtractCopilotOtelUsage(artifactPath)
               ?? ExtractCopilotStderrUsage(artifactPath);
    }

    private static AgentUsage? ExtractCopilotOtelUsage(string artifactPath)
    {
        var otelPath = Path.Combine(artifactPath, "copilot-otel.jsonl");
        if (!File.Exists(otelPath))
            return null;

        AgentUsage? latestMetricUsage = null;
        long spanInputTokens = 0;
        long spanOutputTokens = 0;
        var anySpanUsage = false;

        try
        {
            foreach (var line in File.ReadLines(otelPath))
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                using var doc = JsonDocument.Parse(line);
                var metricUsage = TryParseCopilotOtelMetricUsage(doc.RootElement, Path.GetFileName(otelPath));
                if (metricUsage != null)
                    latestMetricUsage = metricUsage;

                var spanUsage = TryParseCopilotOtelSpanUsage(doc.RootElement, Path.GetFileName(otelPath));
                if (spanUsage == null)
                    continue;

                if (spanUsage.InputTokens.HasValue)
                {
                    spanInputTokens += spanUsage.InputTokens.Value;
                    anySpanUsage = true;
                }

                if (spanUsage.OutputTokens.HasValue)
                {
                    spanOutputTokens += spanUsage.OutputTokens.Value;
                    anySpanUsage = true;
                }
            }
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }

        if (latestMetricUsage != null)
            return latestMetricUsage;

        return anySpanUsage
            ? new AgentUsage(
                ClampToInt(spanInputTokens),
                ClampToInt(spanOutputTokens),
                $"{Path.GetFileName(otelPath)}:spans")
            : null;
    }

    private static AgentUsage? TryParseCopilotOtelMetricUsage(JsonElement root, string sourceFile)
    {
        AgentUsage? latest = null;
        foreach (var obj in EnumerateObjects(root))
        {
            if (!TryReadString(obj, "name", out var name) ||
                !name.Equals("gen_ai.client.token.usage", StringComparison.OrdinalIgnoreCase))
                continue;

            var parsed = TryParseCopilotTokenUsageMetric(obj, sourceFile);
            if (parsed != null)
                latest = parsed;
        }

        return latest;
    }

    private static AgentUsage? TryParseCopilotTokenUsageMetric(JsonElement metric, string sourceFile)
    {
        long inputTokens = 0;
        long outputTokens = 0;
        var any = false;

        foreach (var point in EnumerateObjects(metric))
        {
            var count = ReadTokenMetricValue(point);
            if (!count.HasValue || !TryReadTokenType(point, out var tokenType))
                continue;

            if (IsInputTokenType(tokenType))
            {
                inputTokens += count.Value;
                any = true;
            }
            else if (IsOutputTokenType(tokenType))
            {
                outputTokens += count.Value;
                any = true;
            }
        }

        if (!any)
            return null;

        return new AgentUsage(
            ClampToInt(inputTokens),
            ClampToInt(outputTokens),
            $"{sourceFile}:gen_ai.client.token.usage");
    }

    private static AgentUsage? TryParseCopilotOtelSpanUsage(JsonElement root, string sourceFile)
    {
        long inputTokens = 0;
        long outputTokens = 0;
        var any = false;

        foreach (var obj in EnumerateObjects(root))
        {
            if (!TryReadString(obj, "type", out var type) ||
                !type.Equals("span", StringComparison.OrdinalIgnoreCase) ||
                !TryReadString(obj, "name", out var name) ||
                !name.StartsWith("chat ", StringComparison.OrdinalIgnoreCase) ||
                !TryGetObject(obj, "attributes", out var attributes))
                continue;

            // Copilot's gen_ai.usage.input_tokens already includes cached/write input.
            // Cache attributes are detail fields and must not be added on top.
            var input = ReadInt(attributes, "gen_ai.usage.input_tokens") ??
                        ReadInt(attributes, "gen_ai.usage.prompt_tokens") ??
                        Sum(
                            ReadInt(attributes, "gen_ai.usage.cache_read_input_tokens"),
                            ReadInt(attributes, "gen_ai.usage.cache_creation_input_tokens"));
            var output = ReadInt(attributes, "gen_ai.usage.output_tokens") ??
                         ReadInt(attributes, "gen_ai.usage.completion_tokens") ??
                         ReadInt(attributes, "gen_ai.usage.reasoning_output_tokens") ??
                         ReadInt(attributes, "gen_ai.usage.reasoning_tokens");

            if (input.HasValue)
            {
                inputTokens += input.Value;
                any = true;
            }

            if (output.HasValue)
            {
                outputTokens += output.Value;
                any = true;
            }
        }

        if (!any)
            return null;

        return new AgentUsage(
            ClampToInt(inputTokens),
            ClampToInt(outputTokens),
            $"{sourceFile}:span.usage");
    }

    private static AgentUsage? ExtractCopilotStderrUsage(string artifactPath)
    {
        var stderrPath = Path.Combine(artifactPath, "copilot.stderr.log");
        if (!File.Exists(stderrPath))
            return null;

        AgentUsage? latest = null;
        foreach (var line in File.ReadLines(stderrPath))
        {
            var parsed = TryParseCopilotTokenLine(line, Path.GetFileName(stderrPath));
            if (parsed != null)
                latest = parsed;
        }

        return latest;
    }

    private static AgentUsage? TryParseCopilotTokenLine(string line, string sourceFile)
    {
        var match = Regex.Match(
            line,
            @"Tokens\s+.*?(?<input>[\d.,]+)\s*(?<inputSuffix>[kKmM]?).*?(?:\u2022|\|).*?(?<output>[\d.,]+)\s*(?<outputSuffix>[kKmM]?)",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        if (!match.Success)
            return null;

        var inputTokens = ParseScaledTokenCount(
            match.Groups["input"].Value,
            match.Groups["inputSuffix"].Value);
        var outputTokens = ParseScaledTokenCount(
            match.Groups["output"].Value,
            match.Groups["outputSuffix"].Value);
        if (!inputTokens.HasValue && !outputTokens.HasValue)
            return null;

        return new AgentUsage(
            inputTokens,
            outputTokens,
            $"{sourceFile}:tokens-line");
    }

    private static long? ReadTokenMetricValue(JsonElement point)
    {
        return ReadLong(point, "sum") ??
               ReadLong(point, "value") ??
               (TryGetObject(point, "value", out var value)
                   ? ReadLong(value, "sum") ??
                     ReadLong(value, "value") ??
                     ReadLong(value, "asDouble") ??
                     ReadLong(value, "asInt") ??
                     ReadLong(value, "doubleValue") ??
                     ReadLong(value, "intValue")
                   : null) ??
               ReadLong(point, "asDouble") ??
               ReadLong(point, "asInt") ??
               ReadLong(point, "doubleValue") ??
               ReadLong(point, "intValue");
    }

    private static bool TryReadTokenType(JsonElement point, out string tokenType)
    {
        foreach (var key in new[] { "gen_ai.token.type", "token.type", "type" })
        {
            if (TryReadAttributeString(point, key, out tokenType))
                return true;
        }

        tokenType = string.Empty;
        return false;
    }

    private static bool IsInputTokenType(string tokenType)
    {
        var normalized = tokenType.Trim().ToLowerInvariant();
        return normalized is "input" or "input_tokens" or "prompt" or "prompt_tokens" or
            "cache" or "cached" or "cached_input" or "cached_input_tokens" or
            "cache_read" or "cache_read_input_tokens" or "cache_write" or "cache_creation_input_tokens";
    }

    private static bool IsOutputTokenType(string tokenType)
    {
        var normalized = tokenType.Trim().ToLowerInvariant();
        return normalized is "output" or "output_tokens" or "completion" or "completion_tokens" or
            "reasoning" or "reasoning_tokens" or "reasoning_output_tokens";
    }

    private static int? ReadCopilotAttributeTokenSum(JsonElement obj, params string[] keys)
    {
        long total = 0;
        var any = false;
        foreach (var key in keys)
        {
            var value = ReadAttributeLong(obj, key);
            if (!value.HasValue)
                continue;

            total += value.Value;
            any = true;
        }

        return any ? ClampToInt(total) : null;
    }

    private static long? ReadAttributeLong(JsonElement obj, string key)
    {
        if (obj.ValueKind == JsonValueKind.Object &&
            obj.TryGetProperty(key, out var direct))
            return ReadLong(direct);

        if (!TryGetAttributeValue(obj, key, out var value))
            return null;

        return ReadLong(value);
    }

    private static bool TryReadAttributeString(JsonElement obj, string key, out string value)
    {
        if (obj.ValueKind == JsonValueKind.Object &&
            obj.TryGetProperty(key, out var direct) &&
            TryReadStringValue(direct, out value))
            return true;

        if (TryGetAttributeValue(obj, key, out var attributeValue) &&
            TryReadStringValue(attributeValue, out value))
            return true;

        value = string.Empty;
        return false;
    }

    private static bool TryGetAttributeValue(JsonElement obj, string key, out JsonElement value)
    {
        if (!obj.TryGetProperty("attributes", out var attributes))
        {
            value = default;
            return false;
        }

        if (attributes.ValueKind == JsonValueKind.Object)
            return attributes.TryGetProperty(key, out value);

        if (attributes.ValueKind == JsonValueKind.Array)
        {
            foreach (var attribute in attributes.EnumerateArray())
            {
                if (attribute.ValueKind != JsonValueKind.Object ||
                    !TryReadString(attribute, "key", out var attributeKey) ||
                    !attributeKey.Equals(key, StringComparison.OrdinalIgnoreCase) ||
                    !attribute.TryGetProperty("value", out value))
                    continue;

                return true;
            }
        }

        value = default;
        return false;
    }

    private static long? ReadLong(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var value))
            return null;

        return ReadLong(value);
    }

    private static long? ReadLong(JsonElement value)
    {
        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var number) => number,
            JsonValueKind.Number when value.TryGetDecimal(out var number) =>
                (long)Math.Round(number, MidpointRounding.AwayFromZero),
            JsonValueKind.String when decimal.TryParse(
                value.GetString(),
                NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands,
                CultureInfo.InvariantCulture,
                out var number) => (long)Math.Round(number, MidpointRounding.AwayFromZero),
            JsonValueKind.Object => ReadLong(value, "sum") ??
                                    ReadLong(value, "intValue") ??
                                    ReadLong(value, "doubleValue") ??
                                    ReadLong(value, "stringValue"),
            _ => null
        };
    }

    private static bool TryReadString(JsonElement obj, string propertyName, out string value)
    {
        if (obj.TryGetProperty(propertyName, out var property) &&
            TryReadStringValue(property, out value))
            return true;

        value = string.Empty;
        return false;
    }

    private static bool TryReadStringValue(JsonElement valueElement, out string value)
    {
        if (valueElement.ValueKind == JsonValueKind.String)
        {
            value = valueElement.GetString() ?? string.Empty;
            return true;
        }

        if (valueElement.ValueKind == JsonValueKind.Object &&
            valueElement.TryGetProperty("stringValue", out var stringValue) &&
            stringValue.ValueKind == JsonValueKind.String)
        {
            value = stringValue.GetString() ?? string.Empty;
            return true;
        }

        value = string.Empty;
        return false;
    }

    private static int? ParseScaledTokenCount(string value, string suffix)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var normalized = value.Replace(",", string.Empty);
        if (!decimal.TryParse(
                normalized,
                NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands,
                CultureInfo.InvariantCulture,
                out var parsed))
            return null;

        var scale = suffix.ToLowerInvariant() switch
        {
            "k" => 1_000m,
            "m" => 1_000_000m,
            _ => 1m
        };

        return ClampToInt((long)Math.Round(parsed * scale, MidpointRounding.AwayFromZero));
    }

    private static int? Sum(params int?[] values)
    {
        long total = 0;
        var any = false;
        foreach (var value in values)
        {
            if (!value.HasValue) continue;
            total += value.Value;
            any = true;
        }

        return any ? ClampToInt(total) : null;
    }

    private static int? ReadInt(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var value))
            return null;

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var number) => ClampToInt(number),
            JsonValueKind.String when long.TryParse(value.GetString(), out var number) => ClampToInt(number),
            _ => null
        };
    }

    private static bool TryGetObject(JsonElement obj, string propertyName, out JsonElement value)
    {
        if (obj.TryGetProperty(propertyName, out value) &&
            value.ValueKind == JsonValueKind.Object)
            return true;

        value = default;
        return false;
    }

    private static IEnumerable<JsonElement> EnumerateNamedObjects(JsonElement element, string propertyName)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.NameEquals(propertyName) &&
                    property.Value.ValueKind == JsonValueKind.Object)
                    yield return property.Value;

                foreach (var match in EnumerateNamedObjects(property.Value, propertyName))
                    yield return match;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            foreach (var match in EnumerateNamedObjects(item, propertyName))
                yield return match;
        }
    }

    private static IEnumerable<JsonElement> EnumerateObjects(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            yield return element;
            foreach (var property in element.EnumerateObject())
            foreach (var match in EnumerateObjects(property.Value))
                yield return match;
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            foreach (var match in EnumerateObjects(item))
                yield return match;
        }
    }

    private static bool TryFindObjectProperty(JsonElement element, string propertyName, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (TryGetObject(element, propertyName, out value))
                return true;

            foreach (var property in element.EnumerateObject())
            {
                if (TryFindObjectProperty(property.Value, propertyName, out value))
                    return true;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                if (TryFindObjectProperty(item, propertyName, out value))
                    return true;
            }
        }

        value = default;
        return false;
    }

    internal static int ClampToInt(long value)
    {
        if (value > int.MaxValue) return int.MaxValue;
        if (value < int.MinValue) return int.MinValue;
        return (int)value;
    }
}
