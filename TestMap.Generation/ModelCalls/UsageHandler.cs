namespace TestMap.Generation.ModelCalls;

/// <summary>Counts the tokens of the calls that TestMap itself makes to a model, from what the server answers.</summary>
public sealed class UsageHandler : DelegatingHandler
{
    private static readonly AsyncLocal<ModelUsageCounter?> Current = new();

    public UsageHandler()
        : base(new SocketsHttpHandler())
    {
    }

    internal UsageHandler(HttpMessageHandler inner)
        : base(inner)
    {
    }

    /// <summary>Runs the calls of <paramref name="work"/> and counts their tokens, also those of a call that is repeated.</summary>
    /// <param name="counter">Stays at zero when the provider doesn't use this handler.</param>
    public static async Task<T> CountAsync<T>(ModelUsageCounter counter, Func<Task<T>> work)
    {
        // The change ends with this method, since it is async.
        Current.Value = counter;
        return await work();
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        if (Current.Value is not { } counter || !response.IsSuccessStatusCode) return response;

        // None of TestMap's own calls asks for a stream. What is read here stays there for the caller.
        await response.Content.LoadIntoBufferAsync(cancellationToken);
        var reader = new ModelUsageReader();
        reader.Read(await response.Content.ReadAsByteArrayAsync(cancellationToken));
        counter.Add(reader.Finish());
        return response;
    }
}
