using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TestMap.Services.ProjectDiscovery;

/// <summary>The SDK that a global.json asks for.</summary>
/// <param name="Version">Empty when the file names none, or can't be read.</param>
/// <param name="RollForward">Empty when the file sets none.</param>
internal sealed record GlobalJsonSdk(string Version, string RollForward, int? Line)
{
    public const string FileName = "global.json";

    private static readonly GlobalJsonSdk None = new(string.Empty, string.Empty, null);

    public static GlobalJsonSdk Read(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return None;

        try
        {
            var sdk = JObject.Parse(File.ReadAllText(path))["sdk"];
            var version = sdk?["version"];
            return new GlobalJsonSdk(
                version?.ToString() ?? string.Empty,
                sdk?["rollForward"]?.ToString() ?? string.Empty,
                version is IJsonLineInfo info && info.HasLineInfo() ? info.LineNumber : null);
        }
        catch
        {
            return None;
        }
    }
}
