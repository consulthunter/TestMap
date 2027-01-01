using System.Text;
using TestMap.Models.Experiment;
using TestMap.Services.ModelCalls;
using TestMap.Services.TestGeneration;

namespace TestMap.UnitTests.ModelCalls;

/// <summary>What a model server says about tokens, in every form that an agent or TestMap can get it in.</summary>
public sealed class ModelUsageReaderTests
{
    public static TheoryData<string, string, long?, long?> Answers => new()
    {
        {
            "chat", """
                    {
                      "choices": [ { "message": { "content": "data: {\"usage\": {\"prompt_tokens\": 9}}\n" } } ],
                      "usage": {
                        "prompt_tokens": 120,
                        "completion_tokens": 30,
                        "prompt_tokens_details": { "cached_tokens": 100 }
                      }
                    }
                    """, 120, 30
        },
        {
            "chat as a stream", """
                                data: {"choices":[{"delta":{"content":"a"}}],"usage":null}

                                data: {"choices":[],"usage":{"prompt_tokens":120,"completion_tokens":30}}

                                data: [DONE]

                                """, 120, 30
        },
        { "chat as a stream that doesn't say", "data: {\"choices\":[{\"delta\":{}}]}\n\ndata: [DONE]\n\n", null, null },
        {
            "responses", """{"output":[],"usage":{"input_tokens":120,"input_tokens_details":{"cached_tokens":100},"output_tokens":30}}""",
            120, 30
        },
        {
            "responses as a stream", """
                                     event: response.created
                                     data: {"type":"response.created","response":{"usage":null}}

                                     event: response.completed
                                     data: {"type":"response.completed","response":{"usage":{"input_tokens":120,"output_tokens":30}}}

                                     """, 120, 30
        },
        {
            "messages",
            """{"content":[],"usage":{"input_tokens":20,"cache_creation_input_tokens":60,"cache_read_input_tokens":40,"output_tokens":30}}""",
            120, 30
        },
        {
            "messages as a stream", """
                                    event: message_start
                                    data: {"type":"message_start","message":{"usage":{"input_tokens":20,"cache_read_input_tokens":100,"output_tokens":1}}}

                                    event: message_delta
                                    data: {"type":"message_delta","delta":{},"usage":{"output_tokens":30}}

                                    """, 120, 30
        },
        {
            "ollama as a stream",
            "{\"response\":\"a\",\"done\":false}\n{\"response\":\"\",\"done\":true,\"prompt_eval_count\":120,\"eval_count\":30}\n", 120, 30
        },
        { "no JSON", "<html>\n{\"usage\":", null, null },
        { "nothing", "", null, null }
    };

    [Theory]
    [Trait("Category", "Unit")]
    [MemberData(nameof(Answers))]
    public void Usage_IsTheSameHoweverTheAnswerIsCutUp(string form, string answer, long? input, long? output)
    {
        var bytes = Encoding.UTF8.GetBytes(answer);
        foreach (var size in new[] { 1, 7, 64, 4096 })
        {
            var reader = new ModelUsageReader();
            foreach (var piece in bytes.Chunk(size)) reader.Read(piece);

            var usage = reader.Finish();

            Assert.True((usage?.Input, usage?.Output) == (input, output), $"{form} in pieces of {size}: {usage}");
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task OwnCalls_AreCountedForWhoeverMadeThem_AlsoWhenOneIsRepeated()
    {
        var server = new ScriptedServer(
            (503, "{}"), (200, """{"usage":{"prompt_tokens":5,"completion_tokens":2}}"""),
            (200, """{"usage":{"prompt_tokens":6,"completion_tokens":3}}"""));
        using var client = new HttpClient(new UsageHandler(server));
        var counter = new ModelUsageCounter();

        var answer = await UsageHandler.CountAsync(counter, async () =>
        {
            await client.GetAsync("http://model/");
            await client.GetAsync("http://model/");
            return await client.GetStringAsync("http://model/");
        });
        server.Add(200, """{"usage":{"prompt_tokens":100,"completion_tokens":100}}""");
        await client.GetAsync("http://model/");

        Assert.Contains("\"prompt_tokens\":6", answer);
        Assert.Equal((2, new ModelUsage(11, 5)), (counter.Answers, counter.Total));
    }

    /// <summary>What the server said comes first. An estimate takes its place when an answer didn't say.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(new[] { 10 }, true, 10, 1, 11, TokenUsageVocabulary.CompleteReported, TokenUsageVocabulary.ModelAnswers)]
    [InlineData(new[] { 10, 20 }, false, 30, 2, null, TokenUsageVocabulary.Partial, TokenUsageVocabulary.ModelAnswers)]
    [InlineData(new[] { 10, 0 }, true, 7, 8, 15, TokenUsageVocabulary.CompleteEstimated, TokenUsageVocabulary.Cl100kLocalEstimate)]
    [InlineData(new int[0], true, 7, 8, 15, TokenUsageVocabulary.CompleteEstimated, TokenUsageVocabulary.Cl100kLocalEstimate)]
    public void Tokens_OfAStep(int[] said, bool isComplete, int input, int output, int? total, string status, string source)
    {
        var counter = new ModelUsageCounter();
        foreach (var tokens in said) counter.Add(tokens == 0 ? null : new ModelUsage(tokens, 1));

        var step = StepTokens.From(counter, 7, 8, isComplete);

        Assert.Equal(new StepTokens(input, output, status, source), step);
        Assert.Equal(total, step.Total);
        Assert.True(TokenUsageVocabulary.IsValid(step.Status, step.Input, step.Output, step.Total));
    }
}

/// <summary>A model server that gives its answers one after the other, and remembers what it was asked.</summary>
internal sealed class ScriptedServer : HttpMessageHandler
{
    private readonly Queue<(int Status, HttpContent Content)> _answers = new();

    public ScriptedServer(params (int Status, string Body)[] answers)
    {
        foreach (var (status, body) in answers) Add(status, body);
    }

    public List<(string Request, string Body, Dictionary<string, string> Headers)> Asked { get; } = [];

    public void Add(int status, string body)
    {
        _answers.Enqueue((status, new StringContent(body)));
    }

    public void Add(Stream body)
    {
        _answers.Enqueue((200, new StreamContent(body)));
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Asked.Add(($"{request.Method} {request.RequestUri}",
            request.Content == null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken),
            request.Headers.ToDictionary(x => x.Key, x => string.Join(",", x.Value), StringComparer.OrdinalIgnoreCase)));
        if (!_answers.TryDequeue(out var answer)) throw new HttpRequestException(HttpRequestError.ConnectionError, "gone");
        return new HttpResponseMessage((System.Net.HttpStatusCode)answer.Status) { Content = answer.Content };
    }
}
