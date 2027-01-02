using System.IO.Pipelines;
using System.Net;
using System.Text;
using System.Text.Json;
using TestMap.Generation.ModelCalls;

namespace TestMap.UnitTests.ModelCalls;

/// <summary>What an agent can do with the address it gets, and what it can't.</summary>
public sealed class ModelProxyTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("testmap-proxy-").FullName;
    private readonly HttpClient _agent = new(new SocketsHttpHandler { UseProxy = false });

    private string Record => Path.Combine(_folder, "calls.jsonl");

    public void Dispose()
    {
        _agent.Dispose();
        Directory.Delete(_folder, true);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("openai", null, "https://api.openai.com/v1", "Authorization", "Bearer k")]
    [InlineData("openai", "https://models.example.com/api/", "https://models.example.com/api", "Authorization", "Bearer k")]
    [InlineData("openai", "http://host.docker.internal:8000/v1", "http://localhost:8000/v1", "Authorization", "Bearer k")]
    [InlineData("anthropic", "", "https://api.anthropic.com", "x-api-key", "k")]
    [InlineData("ollama", "http://localhost:11434", "http://localhost:11434", "Authorization", "Bearer k")]
    public void Server_HasTheProvidersAddressAndKey(string provider, string? address, string expected, string header, string key)
    {
        Assert.Equal(new ModelServer(expected, header, key), ModelServer.Find(provider, address, "k"));
        Assert.Equal(new ModelServer(expected, null, null), ModelServer.Find(provider, address, ""));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("amazon")]
    [InlineData("google-gemini")]
    [InlineData("")]
    public void Server_OfAnotherProvider_IsNotGuessed(string provider)
    {
        Assert.Null(ModelServer.Find(provider, null, "k"));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Call_GetsTheKeyOnTheWay_AndItsTokensAreCounted()
    {
        var server = new ScriptedServer((200, """{"usage":{"prompt_tokens":5,"completion_tokens":2}}"""));
        await using var proxy = await StartAsync(server);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Address(proxy)}/chat/completions?x=1")
        {
            Content = new StringContent("{\"model\":\"m\"}", Encoding.UTF8, "application/json")
        };
        request.Headers.Add("Authorization", "Bearer kept-by-testmap");
        request.Headers.Add("anthropic-version", "1");

        var answer = await _agent.SendAsync(request);

        Assert.Equal((HttpStatusCode.OK, """{"usage":{"prompt_tokens":5,"completion_tokens":2}}"""),
            (answer.StatusCode, await answer.Content.ReadAsStringAsync()));
        var asked = Assert.Single(server.Asked);
        Assert.Equal(("POST https://model.example.com/v1/chat/completions?x=1", "{\"model\":\"m\"}"), (asked.Request, asked.Body));
        Assert.Equal(("Bearer real", "1"), (asked.Headers["Authorization"], asked.Headers["anthropic-version"]));
        Assert.Equal((1, new ModelUsage(5, 2)), (proxy.Usage.Answers, proxy.Usage.Total));
        var record = JsonDocument.Parse(Assert.Single(await File.ReadAllLinesAsync(Record))).RootElement;
        Assert.Equal(("/chat/completions", 200, 5),
            (record.GetProperty("path").GetString(), record.GetProperty("status").GetInt32(), record.GetProperty("input_tokens").GetInt32()));
        Assert.DoesNotContain("real", await File.ReadAllTextAsync(Record));
    }

    /// <summary>A failed call, the list of models and the counting of a prompt take no tokens. An answer that doesn't say does.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Tokens_AreUnknown_WhenOneAnswerDidNotSay()
    {
        var server = new ScriptedServer((429, "{}"), (200, "{}"), (200, """{"input_tokens":9}"""), (200, """{"usage":{"input_tokens":5,"output_tokens":2}}"""), (200, "{}"));
        await using var proxy = await StartAsync(server);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await PostAsync("/messages")).StatusCode);
        await _agent.GetAsync($"{Address(proxy)}/models");
        await PostAsync("/messages/count_tokens");
        await PostAsync("/messages");
        Assert.Equal((1, new ModelUsage(5, 2)), (proxy.Usage.Answers, proxy.Usage.Total));
        await PostAsync("/messages");

        Assert.Equal((2, null), (proxy.Usage.Answers, proxy.Usage.Total));
        return;

        Task<HttpResponseMessage> PostAsync(string path) => _agent.PostAsync(Address(proxy) + path, new StringContent("{}"));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("/v1/chat/completions", HttpStatusCode.NotFound)]
    [InlineData("/", HttpStatusCode.NotFound)]
    [InlineData("{secret}x/models", HttpStatusCode.NotFound)]
    [InlineData("{secret}/a/%2E%2E/%2E%2E/admin", HttpStatusCode.NotFound)]
    [InlineData("{secret}/testmap-health", HttpStatusCode.OK)]
    public async Task OtherPaths_NeverReachTheServer(string path, HttpStatusCode expected)
    {
        var server = new ScriptedServer();
        await using var proxy = await StartAsync(server);
        var address = new Uri(
            $"http://127.0.0.1:{proxy.Port}{path.Replace("{secret}", proxy.Path)}",
            new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true });

        Assert.Equal(expected, (await _agent.GetAsync(address)).StatusCode);

        Assert.Empty(server.Asked);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task ServerThatIsGone_IsSaid_AndNoAnswer()
    {
        await using var proxy = await StartAsync(new ScriptedServer());

        var answer = await _agent.PostAsync($"{Address(proxy)}/messages", new StringContent("{}"));

        Assert.Equal(HttpStatusCode.BadGateway, answer.StatusCode);
        Assert.Contains("can't be reached", await answer.Content.ReadAsStringAsync());
        Assert.Equal((0, null), (proxy.Usage.Answers, proxy.Usage.Total));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Stream_ArrivesPieceByPiece()
    {
        var pipe = new Pipe();
        var server = new ScriptedServer();
        server.Add(pipe.Reader.AsStream());
        await using var proxy = await StartAsync(server);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Address(proxy)}/messages") { Content = new StringContent("{}") };

        await pipe.Writer.WriteAsync("data: {\"message\":{\"usage\":{\"input_tokens\":5,\"output_tokens\":1}}}\n\n"u8.ToArray());
        using var answer = await _agent.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        using var reader = new StreamReader(await answer.Content.ReadAsStreamAsync());
        var first = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
        await pipe.Writer.WriteAsync("data: {\"usage\":{\"output_tokens\":2}}\n\n"u8.ToArray());
        await pipe.Writer.CompleteAsync();
        var rest = await reader.ReadToEndAsync();

        Assert.Contains("input_tokens", first);
        Assert.Contains("\"output_tokens\":2", rest);
        // The agent can have the last piece a moment before it is counted.
        for (var i = 0; proxy.Usage.Answers == 0 && i < 200; i++) await Task.Delay(50);
        Assert.Equal(new ModelUsage(5, 2), proxy.Usage.Total);
    }

    private Task<ModelProxy> StartAsync(ScriptedServer server)
    {
        return ModelProxy.StartAsync(
            new ModelServer("https://model.example.com/v1", "Authorization", "Bearer real"), IPAddress.Loopback, Record, server);
    }

    private static string Address(ModelProxy proxy)
    {
        return $"http://127.0.0.1:{proxy.Port}{proxy.Path}";
    }
}
