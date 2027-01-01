using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Primitives;

namespace TestMap.Generation.ModelCalls;

/// <summary>
/// Passes the calls of one agent on to its model server, and to nowhere else. It adds the key, which the agent never gets,
/// and counts the tokens.
/// </summary>
public sealed class ModelProxy : IAsyncDisposable
{
    /// <summary>They are about one connection, or are set anew. The key that an agent sends isn't one.</summary>
    private static readonly HashSet<string> NotPassedOn = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Connection", "Keep-Alive", "Proxy-Connection", "Proxy-Authorization", "TE", "Trailer", "Transfer-Encoding",
        "Upgrade", "Expect", "Authorization", "x-api-key", "api-key", "x-goog-api-key", "Cookie",
        // The answer is read here, so it has to come as plain text.
        "Accept-Encoding"
    };

    /// <summary>What a container asks for to find out whether it gets here. It isn't passed on.</summary>
    public const string HealthPath = "/testmap-health";

    private readonly ModelServer _server;
    private readonly HttpClient _client;
    private readonly string _secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
    private readonly string? _recordPath;
    private readonly SemaphoreSlim _record = new(1, 1);
    private WebApplication? _application;

    private ModelProxy(ModelServer server, string? recordPath, HttpMessageHandler? handler)
    {
        _server = server;
        _recordPath = recordPath;
        _client = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            // The time limit of the attempt is the only one.
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    public ModelUsageCounter Usage { get; } = new();
    public int Port { get; private set; }

    /// <summary>What comes after the address. Nothing else on the network of the containers knows it.</summary>
    public string Path => "/" + _secret;

    /// <param name="address">Where it listens, on a port that is free.</param>
    /// <param name="recordPath">Gets one line for each call, without what was said.</param>
    public static async Task<ModelProxy> StartAsync(
        ModelServer server, IPAddress address, string? recordPath = null, HttpMessageHandler? handler = null)
    {
        var proxy = new ModelProxy(server, recordPath, handler);
        // Without its usual defaults, which read settings from the environment and from the current folder.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(options =>
        {
            options.Listen(address, 0);
            options.Limits.MaxRequestBodySize = null;
            options.Limits.MinRequestBodyDataRate = null;
            options.Limits.MinResponseDataRate = null;
        });
        // Ctrl+C is TestMap's own business.
        builder.Services.AddSingleton<IHostLifetime, NoLifetime>();
        proxy._application = builder.Build();
        proxy._application.Run(proxy.PassOnAsync);
        await proxy._application.StartAsync();
        proxy.Port = new Uri(proxy._application.Urls.First()).Port;
        return proxy;
    }

    public async ValueTask DisposeAsync()
    {
        if (_application != null) await _application.DisposeAsync();
        _client.Dispose();
    }

    private async Task PassOnAsync(HttpContext call)
    {
        if (!call.Request.Path.StartsWithSegments(Path, StringComparison.Ordinal, out var rest))
        {
            call.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (rest == HealthPath) return;

        var started = DateTimeOffset.UtcNow;
        var usage = new ModelUsageReader();
        HttpResponseMessage? answer = null;
        try
        {
            using var request = Create(call.Request, rest);
            answer = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, call.RequestAborted);
            call.Response.StatusCode = (int)answer.StatusCode;
            foreach (var (name, values) in answer.Headers.Concat(answer.Content.Headers))
                if (!NotPassedOn.Contains(name) && name is not ("Content-Length" or "Set-Cookie" or "Location"))
                    call.Response.Headers[name] = new StringValues(values.ToArray());

            call.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
            await using var body = await answer.Content.ReadAsStreamAsync(call.RequestAborted);
            var buffer = new byte[1 << 16];
            int count;
            while ((count = await body.ReadAsync(buffer, call.RequestAborted)) > 0)
            {
                usage.Read(buffer.AsSpan(0, count));
                await call.Response.Body.WriteAsync(buffer.AsMemory(0, count), call.RequestAborted);
            }
        }
        catch (HttpRequestException problem) when (!call.Response.HasStarted)
        {
            call.Response.StatusCode = StatusCodes.Status502BadGateway;
            await call.Response.WriteAsync($"The model server can't be reached: {problem.HttpRequestError}.");
        }
        finally
        {
            var found = usage.Finish();
            // Asking for the list of models, for example, takes no tokens.
            if (answer is { IsSuccessStatusCode: true } && HttpMethods.IsPost(call.Request.Method) && !IsCount(rest)) Usage.Add(found);
            await RecordAsync(started, call, rest, found);
            answer?.Dispose();
        }
    }

    /// <summary>Anthropic's interface for only counting the tokens of a prompt.</summary>
    private static bool IsCount(PathString rest)
    {
        return rest.Value!.EndsWith("/count_tokens", StringComparison.Ordinal);
    }

    private HttpRequestMessage Create(HttpRequest from, PathString rest)
    {
        var request = new HttpRequestMessage(
            new HttpMethod(from.Method), new Uri(_server.Address + rest.ToUriComponent() + from.QueryString.ToUriComponent()));
        if (from.ContentLength > 0 || from.Headers.TransferEncoding.Count > 0) request.Content = new StreamContent(from.Body);
        foreach (var (name, values) in from.Headers)
            if (!NotPassedOn.Contains(name) && !request.Headers.TryAddWithoutValidation(name, values.AsEnumerable()))
                request.Content?.Headers.TryAddWithoutValidation(name, values.AsEnumerable());
        if (_server.KeyHeader != null) request.Headers.TryAddWithoutValidation(_server.KeyHeader, _server.Key);
        return request;
    }

    private async Task RecordAsync(DateTimeOffset started, HttpContext call, PathString rest, ModelUsage? usage)
    {
        if (_recordPath == null) return;
        var line = System.Text.Json.JsonSerializer.Serialize(new
        {
            started_at_utc = started.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
            seconds = Math.Round((DateTimeOffset.UtcNow - started).TotalSeconds, 3),
            method = call.Request.Method,
            path = rest.Value,
            status = call.Response.StatusCode,
            input_tokens = usage?.Input,
            output_tokens = usage?.Output
        });
        await _record.WaitAsync();
        try
        {
            await File.AppendAllTextAsync(_recordPath, line + "\n", new UTF8Encoding(false));
        }
        catch (IOException)
        {
            // The sum is what counts, and it isn't read from this file.
        }
        finally
        {
            _record.Release();
        }
    }

    private sealed class NoLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
