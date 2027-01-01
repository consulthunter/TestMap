using TestMap.Services.AgentTools;

namespace TestMap.UnitTests.AgentTools;

/// <summary>The tokens and the model that agents name in their own logs.</summary>
public sealed class AgentUsageReaderTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public void Read_CodexTurnCompleted_ReturnsInputAndOutputTokens()
    {
        var artifactPath = CreateTempArtifactDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(artifactPath, "codex.events.jsonl"),
                "{\"type\":\"turn.completed\",\"usage\":{\"input_tokens\":208522,\"cached_input_tokens\":189184,\"output_tokens\":2933,\"reasoning_output_tokens\":0}}");

            var usage = AgentUsageReader.Read(artifactPath, "codex");

            Assert.NotNull(usage);
            Assert.Equal(208522, usage.InputTokens);
            Assert.Equal(2933, usage.OutputTokens);
            Assert.Equal("codex.events.jsonl:turn.completed", usage.Source);
        }
        finally
        {
            Directory.Delete(artifactPath, true);
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_ClaudeResult_IncludesCacheInputTokens()
    {
        var artifactPath = CreateTempArtifactDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(artifactPath, "claude.events.jsonl"),
                "{\"type\":\"result\",\"subtype\":\"success\",\"total_cost_usd\":0.20903225,\"usage\":{\"input_tokens\":1666,\"cache_creation_input_tokens\":11481,\"cache_read_input_tokens\":109708,\"output_tokens\":2859}}");

            var usage = AgentUsageReader.Read(artifactPath, "claude");

            Assert.NotNull(usage);
            Assert.Equal(122855, usage.InputTokens);
            Assert.Equal(2859, usage.OutputTokens);
            Assert.Equal("claude.events.jsonl:result", usage.Source);
        }
        finally
        {
            Directory.Delete(artifactPath, true);
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_GeminiStreamJsonResult_SumsModelTokenStats()
    {
        var artifactPath = CreateTempArtifactDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(artifactPath, "gemini.events.jsonl"),
                """
                {"type":"init","model":"gemini-2.5-pro"}
                {"type":"result","response":"done","stats":{"models":{"gemini-2.5-pro":{"tokens":{"prompt":24939,"candidates":20,"total":25113,"cached":21263,"thoughts":154,"tool":0}},"gemini-2.5-flash":{"tokens":{"prompt":8965,"candidates":10,"total":9033,"cached":0,"thoughts":30,"tool":28}}}}}
                """);

            var usage = AgentUsageReader.Read(artifactPath, "gemini");

            Assert.NotNull(usage);
            Assert.Equal(33904, usage.InputTokens);
            Assert.Equal(242, usage.OutputTokens);
            Assert.Equal("gemini.events.jsonl:result.stats.models", usage.Source);
        }
        finally
        {
            Directory.Delete(artifactPath, true);
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_GeminiStreamJsonResult_ParsesCurrentTopLevelTokenStats()
    {
        var artifactPath = CreateTempArtifactDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(artifactPath, "gemini.events.jsonl"),
                """
                {"type":"result","timestamp":"2026-06-05T18:07:27.926Z","status":"error","stats":{"total_tokens":96664,"input_tokens":92798,"output_tokens":1569,"cached":65372,"input":27426,"duration_ms":37313,"tool_calls":5,"models":{"gemini-2.5-pro":{"total_tokens":96664,"input_tokens":92798,"output_tokens":1569,"cached":65372,"input":27426}}}}
                """);

            var usage = AgentUsageReader.Read(artifactPath, "gemini");

            Assert.NotNull(usage);
            Assert.Equal(92798, usage.InputTokens);
            Assert.Equal(3866, usage.OutputTokens);
            Assert.Equal("gemini.events.jsonl:result.stats", usage.Source);
        }
        finally
        {
            Directory.Delete(artifactPath, true);
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_GeminiJsonResult_ParsesConfiguredJsonArtifact()
    {
        var artifactPath = CreateTempArtifactDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(artifactPath, "gemini.json"),
                "{\"type\":\"result\",\"stats\":{\"input_tokens\":100,\"total_tokens\":130}}");

            var usage = AgentUsageReader.Read(artifactPath, "gemini");

            Assert.NotNull(usage);
            Assert.Equal(100, usage.InputTokens);
            Assert.Equal(30, usage.OutputTokens);
            Assert.Equal("gemini.json:result.stats", usage.Source);
        }
        finally
        {
            Directory.Delete(artifactPath, true);
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_OpenHandsPersistedState_SumsConversationMetrics()
    {
        var artifactPath = CreateTempArtifactDirectory();
        try
        {
            var conversationPath = Path.Combine(artifactPath, "openhands-state", "conversations", "abc123");
            Directory.CreateDirectory(conversationPath);
            File.WriteAllText(
                Path.Combine(conversationPath, "base_state.json"),
                """
                {
                  "stats": {
                    "usage_to_metrics": {
                      "agent": {
                        "accumulated_token_usage": {
                          "prompt_tokens": 100,
                          "completion_tokens": 25,
                          "cache_read_tokens": 40,
                          "cache_write_tokens": 5,
                          "reasoning_tokens": 7
                        }
                      },
                      "condenser": {
                        "accumulated_token_usage": {
                          "prompt_tokens": 11,
                          "completion_tokens": 3
                        }
                      }
                    }
                  }
                }
                """);

            var usage = AgentUsageReader.Read(artifactPath, "openhands");

            Assert.NotNull(usage);
            Assert.Equal(111, usage.InputTokens);
            Assert.Equal(28, usage.OutputTokens);
            Assert.EndsWith("base_state.json:stats.usage_to_metrics", usage.Source);
        }
        finally
        {
            Directory.Delete(artifactPath, true);
        }
    }

    /// <summary>
    /// A run killed at the timeout can leave only the all-zero base_state.json written when the
    /// conversation started. That snapshot is not a measurement, so usage must read as missing.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Read_OpenHandsInitialZeroSnapshot_ReturnsNull()
    {
        var artifactPath = CreateTempArtifactDirectory();
        try
        {
            var conversationPath = Path.Combine(artifactPath, "openhands-state", "conversations", "abc123");
            Directory.CreateDirectory(conversationPath);
            File.WriteAllText(
                Path.Combine(conversationPath, "base_state.json"),
                """
                {"stats":{"usage_to_metrics":{"agent":{"accumulated_token_usage":{"prompt_tokens":0,"completion_tokens":0}}}}}
                """);

            var usage = AgentUsageReader.Read(artifactPath, "openhands");

            Assert.Null(usage);
        }
        finally
        {
            Directory.Delete(artifactPath, true);
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_OpenHandsAliases_AreNotDoubleCounted()
    {
        var artifactPath = CreateTempArtifactDirectory();
        try
        {
            var statePath = Path.Combine(artifactPath, "state");
            Directory.CreateDirectory(statePath);
            File.WriteAllText(
                Path.Combine(statePath, "base_state.json"),
                """
                {"accumulated_token_usage":{"prompt_tokens":100,"input_tokens":100,"cache_read_tokens":10,"completion_tokens":20,"output_tokens":20,"reasoning_tokens":5}}
                """);

            var usage = AgentUsageReader.Read(artifactPath, "openhands");

            Assert.NotNull(usage);
            Assert.Equal(100, usage.InputTokens);
            Assert.Equal(20, usage.OutputTokens);
        }
        finally
        {
            Directory.Delete(artifactPath, true);
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_AiderStdoutTokenLine_ReturnsSentAndReceivedTokens()
    {
        var artifactPath = CreateTempArtifactDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(artifactPath, "aider.stdout.log"),
                """
                Some regular aider output.
                Tokens: 3.2k sent, 1.1k received. Cost: $0.03 message, $0.04 session.
                """);

            var usage = AgentUsageReader.Read(artifactPath, "aider");

            Assert.NotNull(usage);
            Assert.Equal(3200, usage.InputTokens);
            Assert.Equal(1100, usage.OutputTokens);
            Assert.Equal("aider.stdout.log:tokens-line", usage.Source);
        }
        finally
        {
            Directory.Delete(artifactPath, true);
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_AiderStdoutWithMultipleTokenLines_SumsRequests()
    {
        var artifactPath = CreateTempArtifactDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(artifactPath, "aider.stdout.log"),
                """
                Tokens: 800 sent, 200 received. Cost: $0.01 message.
                Tokens: 4.5k sent, 900 received. Cost: $0.02 message, $0.03 session.
                """);

            var usage = AgentUsageReader.Read(artifactPath, "aider");

            Assert.NotNull(usage);
            Assert.Equal(5300, usage.InputTokens);
            Assert.Equal(1100, usage.OutputTokens);
        }
        finally
        {
            Directory.Delete(artifactPath, true);
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_CopilotOtelTokenMetric_ReturnsInputAndOutputTokens()
    {
        var artifactPath = CreateTempArtifactDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(artifactPath, "copilot-otel.jsonl"),
                """
                {"name":"gen_ai.client.token.usage","data":{"dataPoints":[{"sum":330400,"attributes":[{"key":"gen_ai.token.type","value":{"stringValue":"input"}}]},{"sum":6200,"attributes":[{"key":"gen_ai.token.type","value":{"stringValue":"output"}}]}]}}
                """);

            var usage = AgentUsageReader.Read(artifactPath, "copilot");

            Assert.NotNull(usage);
            Assert.Equal(330400, usage.InputTokens);
            Assert.Equal(6200, usage.OutputTokens);
            Assert.Equal("copilot-otel.jsonl:gen_ai.client.token.usage", usage.Source);
        }
        finally
        {
            Directory.Delete(artifactPath, true);
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_CopilotOtelHistogramMetric_UsesLatestCumulativeSums()
    {
        var artifactPath = CreateTempArtifactDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(artifactPath, "copilot-otel.jsonl"),
                """
                {"type":"metric","name":"gen_ai.client.token.usage","dataPoints":[{"attributes":{"gen_ai.token.type":"input"},"value":{"count":5,"sum":125033.0}},{"attributes":{"gen_ai.token.type":"output"},"value":{"count":5,"sum":3386.0}}]}
                {"type":"metric","name":"gen_ai.client.token.usage","dataPoints":[{"attributes":{"gen_ai.token.type":"input"},"value":{"count":10,"sum":285026.0}},{"attributes":{"gen_ai.token.type":"output"},"value":{"count":10,"sum":5340.0}}]}
                """);

            var usage = AgentUsageReader.Read(artifactPath, "copilot");

            Assert.NotNull(usage);
            Assert.Equal(285026, usage.InputTokens);
            Assert.Equal(5340, usage.OutputTokens);
            Assert.Equal("copilot-otel.jsonl:gen_ai.client.token.usage", usage.Source);
        }
        finally
        {
            Directory.Delete(artifactPath, true);
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_CopilotOtelSpanFallback_DoesNotDoubleCountCacheDetails()
    {
        var artifactPath = CreateTempArtifactDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(artifactPath, "copilot-otel.jsonl"),
                """
                {"type":"span","name":"chat claude-haiku-4.5","attributes":{"gen_ai.usage.input_tokens":23056,"gen_ai.usage.output_tokens":513,"gen_ai.usage.cache_creation_input_tokens":23046,"gen_ai.usage.reasoning_output_tokens":285}}
                {"type":"span","name":"chat claude-haiku-4.5","attributes":{"gen_ai.usage.input_tokens":23737,"gen_ai.usage.output_tokens":124,"gen_ai.usage.cache_read_input_tokens":23046,"gen_ai.usage.cache_creation_input_tokens":684,"gen_ai.usage.reasoning_output_tokens":124}}
                """);

            var usage = AgentUsageReader.Read(artifactPath, "copilot");

            Assert.NotNull(usage);
            Assert.Equal(46793, usage.InputTokens);
            Assert.Equal(637, usage.OutputTokens);
            Assert.Equal("copilot-otel.jsonl:spans", usage.Source);
        }
        finally
        {
            Directory.Delete(artifactPath, true);
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ReadModel_CopilotOtelResponseModel_WinsOverRequestModel()
    {
        var artifactPath = CreateTempArtifactDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(artifactPath, "copilot-otel.jsonl"),
                """
                {"type":"span","name":"chat gpt-5.2","attributes":{"gen_ai.request.model":"gpt-5.2","gen_ai.response.model":"gpt-5.2-2026-05-01"}}
                """);

            Assert.Equal(
                "gpt-5.2-2026-05-01",
                AgentUsageReader.ReadModel(artifactPath, "copilot"));
        }
        finally
        {
            Directory.Delete(artifactPath, true);
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ReadModel_CopilotOtelSpanNameOnly_ReadsModelFromSpanName()
    {
        var artifactPath = CreateTempArtifactDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(artifactPath, "copilot-otel.jsonl"),
                """
                {"type":"span","name":"chat gpt-5.2","attributes":{"gen_ai.usage.input_tokens":100}}
                {"type":"span","name":"chat claude-haiku-4.5","attributes":{"gen_ai.usage.input_tokens":200}}
                """);

            Assert.Equal(
                "claude-haiku-4.5",
                AgentUsageReader.ReadModel(artifactPath, "copilot"));
        }
        finally
        {
            Directory.Delete(artifactPath, true);
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ReadModel_NoTelemetry_ReturnsNull()
    {
        var artifactPath = CreateTempArtifactDirectory();
        try
        {
            Assert.Null(AgentUsageReader.ReadModel(artifactPath, "copilot"));
            Assert.Null(AgentUsageReader.ReadModel(artifactPath, "codex"));
        }
        finally
        {
            Directory.Delete(artifactPath, true);
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_CopilotStderrTokenFooter_ReturnsInputAndOutputTokens()
    {
        var artifactPath = CreateTempArtifactDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(artifactPath, "copilot.stderr.log"),
                "Tokens     ↑ 330.4k (292.2k cached, 37.4k written) \u2022 ↓ 6.2k (2.4k reasoning)");

            var usage = AgentUsageReader.Read(artifactPath, "copilot");

            Assert.NotNull(usage);
            Assert.Equal(330400, usage.InputTokens);
            Assert.Equal(6200, usage.OutputTokens);
            Assert.Equal("copilot.stderr.log:tokens-line", usage.Source);
        }
        finally
        {
            Directory.Delete(artifactPath, true);
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_MiniSweTrajectory_SumsUsageEntries()
    {
        var artifactPath = CreateTempArtifactDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(artifactPath, "mini-swe-agent-trajectory.json"),
                """
                {
                  "info": {
                    "model_stats": {
                      "instance_cost": 0.02,
                      "api_calls": 2
                    },
                    "exit_status": "Submitted"
                  },
                  "messages": [
                    { "role": "system", "content": "system prompt" },
                    { "role": "user", "content": "task" },
                    {
                      "role": "assistant",
                      "content": "",
                      "extra": {
                        "cost": 0.01,
                        "response": {
                          "id": "r1",
                          "usage": {
                            "completion_tokens": 166,
                            "prompt_tokens": 3481,
                            "total_tokens": 3647,
                            "prompt_tokens_details": {
                              "cached_tokens": 0,
                              "cache_creation_tokens": 3478
                            },
                            "cache_creation_input_tokens": 3478,
                            "cache_read_input_tokens": 0
                          }
                        }
                      }
                    },
                    {
                      "role": "tool",
                      "content": "output",
                      "extra": { "returncode": 0 }
                    },
                    {
                      "role": "assistant",
                      "content": "",
                      "extra": {
                        "cost": 0.01,
                        "response": {
                          "id": "r2",
                          "usage": {
                            "completion_tokens": 473,
                            "prompt_tokens": 14581,
                            "total_tokens": 15054,
                            "prompt_tokens_details": {
                              "cached_tokens": 14163,
                              "cache_creation_tokens": 417
                            },
                            "cache_creation_input_tokens": 417,
                            "cache_read_input_tokens": 14163
                          }
                        }
                      }
                    }
                  ],
                  "trajectory_format": "mini-swe-agent-1.1"
                }
                """);

            var usage = AgentUsageReader.Read(artifactPath, "mini-swe-agent");

            Assert.NotNull(usage);
            Assert.Equal(18062, usage.InputTokens);
            Assert.Equal(639, usage.OutputTokens);
            Assert.Equal("mini-swe-agent-trajectory.json:usage", usage.Source);
        }
        finally
        {
            Directory.Delete(artifactPath, true);
        }
    }

    private static string CreateTempArtifactDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"testmap-tool-usage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }
}
