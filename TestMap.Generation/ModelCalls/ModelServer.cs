namespace TestMap.Generation.ModelCalls;

/// <summary>Where the calls of an agent really go, and with which key. The agent sees neither.</summary>
/// <param name="Address">Without a slash at the end. What the agent asks for is added to it.</param>
public sealed record ModelServer(string Address, string? KeyHeader, string? Key)
{
    /// <summary>The name of this machine from inside a container, which a config for the older agent images can have.</summary>
    private const string HostFromContainer = "host.docker.internal";

    /// <param name="provider">As <c>TESTMAP_LLM_PROVIDER</c> names it.</param>
    /// <param name="address">From the config. Empty for the provider's own.</param>
    /// <returns>Null for a provider whose calls can't be passed on, because its address or its signature isn't that simple.</returns>
    public static ModelServer? Find(string provider, string? address, string? key)
    {
        var (own, header, prefix) = provider switch
        {
            "openai" => ("https://api.openai.com/v1", "Authorization", "Bearer "),
            "anthropic" => ("https://api.anthropic.com", "x-api-key", string.Empty),
            "ollama" => ("http://localhost:11434", "Authorization", "Bearer "),
            _ => (string.Empty, string.Empty, string.Empty)
        };
        if (own.Length == 0) return null;

        var target = new UriBuilder(string.IsNullOrWhiteSpace(address) ? own : address.Trim());
        if (target.Host.Equals(HostFromContainer, StringComparison.OrdinalIgnoreCase)) target.Host = "localhost";
        return new ModelServer(
            target.Uri.GetLeftPart(UriPartial.Path).TrimEnd('/'),
            string.IsNullOrWhiteSpace(key) ? null : header,
            string.IsNullOrWhiteSpace(key) ? null : prefix + key);
    }
}
