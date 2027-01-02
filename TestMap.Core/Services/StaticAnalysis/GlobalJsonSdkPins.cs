using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TestMap.Services.StaticAnalysis;

/// <summary>
/// Finds the global.json files that ask for a .NET SDK this machine doesn't have, and takes that wish
/// out while a project is loaded.
///
/// One current SDK can load projects for older versions, but not when global.json rules it out: the
/// lookup inside MSBuildWorkspace then fails before any project is read, and it has no setting to skip
/// global.json. Only analysis does this. The tests run in a container that has the older SDKs and see
/// the file as it is.
/// </summary>
internal sealed class GlobalJsonSdkPins
{
    private const string FileName = "global.json";
    private static readonly TimeSpan VersionTimeout = TimeSpan.FromMinutes(2);

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static readonly JsonDocumentOptions ReadOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly Func<string, CancellationToken, Task<string?>> _resolveSdk;
    private readonly Dictionary<string, IgnoredSdkPin?> _checked = new(PathComparer);

    public GlobalJsonSdkPins()
        : this(ResolveSdkAsync)
    {
    }

    /// <param name="resolveSdk">Gives the version .NET picks in a directory, or null when it finds none.</param>
    internal GlobalJsonSdkPins(Func<string, CancellationToken, Task<string?>> resolveSdk)
    {
        _resolveSdk = resolveSdk;
    }

    /// <summary>Every pin that was found unusable so far.</summary>
    public IReadOnlyList<IgnoredSdkPin> Ignored => _checked.Values.OfType<IgnoredSdkPin>().ToList();

    /// <summary>
    /// The global.json files that keep a solution or project from loading. Nothing is started for a
    /// repository without a global.json, or with one that doesn't name an SDK.
    /// </summary>
    public async Task<IReadOnlyList<IgnoredSdkPin>> FindUnusableAsync(
        string solutionOrProjectPath,
        CancellationToken cancellationToken)
    {
        var unusable = new List<IgnoredSdkPin>();
        foreach (var path in FindGlobalJsonFiles(solutionOrProjectPath))
        {
            if (!_checked.TryGetValue(path, out var pin))
            {
                pin = await CheckAsync(path, cancellationToken);
                _checked[path] = pin;
            }

            if (pin != null) unusable.Add(pin);
        }

        return unusable;
    }

    /// <summary>
    /// Takes the SDK wish out of the files until the result is disposed. Everything else in them stays,
    /// since <c>msbuild-sdks</c> names packages that projects need to load. The files get their exact
    /// content back.
    /// </summary>
    public static IDisposable Suspend(IReadOnlyList<IgnoredSdkPin> pins)
    {
        var suspended = new SuspendedFiles();
        try
        {
            foreach (var pin in pins) suspended.Replace(pin.GlobalJsonPath);
            return suspended;
        }
        catch
        {
            suspended.Dispose();
            throw;
        }
    }

    internal static string RemoveSdk(string json)
    {
        var root = JsonNode.Parse(json, documentOptions: ReadOptions)!.AsObject();
        root.Remove("sdk");
        return root.ToJsonString();
    }

    private async Task<IgnoredSdkPin?> CheckAsync(string globalJsonPath, CancellationToken cancellationToken)
    {
        var requested = await ReadRequestedSdkAsync(globalJsonPath, cancellationToken);
        if (requested == null) return null;
        if (await _resolveSdk(Path.GetDirectoryName(globalJsonPath)!, cancellationToken) != null) return null;

        // Outside the repository no global.json has a say. If .NET finds nothing there either, the
        // file isn't the problem and is left alone.
        var available = await _resolveSdk(Path.GetTempPath(), cancellationToken);
        return available == null ? null : new IgnoredSdkPin(globalJsonPath, requested, available);
    }

    /// <summary>
    /// The nearest file above the path, which is the one .NET uses, and for a solution also the ones
    /// below it, because its projects may lie under those.
    /// </summary>
    private static IEnumerable<string> FindGlobalJsonFiles(string solutionOrProjectPath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(solutionOrProjectPath));
        var files = new List<string>();

        for (var current = directory; current != null; current = Path.GetDirectoryName(current))
        {
            var candidate = Path.Combine(current, FileName);
            if (!File.Exists(candidate)) continue;
            files.Add(candidate);
            break;
        }

        var isSolution = Path.GetExtension(solutionOrProjectPath)
            .StartsWith(".sln", StringComparison.OrdinalIgnoreCase);
        if (isSolution && Directory.Exists(directory))
            files.AddRange(Directory.EnumerateFiles(
                directory,
                FileName,
                new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                }));

        return files.Distinct(PathComparer);
    }

    private static async Task<string?> ReadRequestedSdkAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var root = JsonNode.Parse(await File.ReadAllTextAsync(path, cancellationToken), documentOptions: ReadOptions);
            var version = root?["sdk"]?["version"]?.ToString();
            if (string.IsNullOrWhiteSpace(version)) return null;

            return $"{version} (rollForward: {root?["sdk"]?["rollForward"]?.ToString() ?? "not set"})";
        }
        catch (Exception exception) when (
            exception is JsonException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task<string?> ResolveSdkAsync(string directory, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo("dotnet", "--version")
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start dotnet.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(VersionTimeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            await error;
            return process.ExitCode == 0 ? (await output).Trim() : null;
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(true);
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException($"'dotnet --version' gave no answer in {VersionTimeout.TotalMinutes:0} minutes.");
        }
    }

    private sealed class SuspendedFiles : IDisposable
    {
        private readonly List<(string Path, byte[] Content, DateTime LastWriteUtc)> _originals = [];

        public void Replace(string path)
        {
            var content = File.ReadAllBytes(path);
            _originals.Add((path, content, File.GetLastWriteTimeUtc(path)));
            using var reader = new StreamReader(new MemoryStream(content), Encoding.UTF8);
            File.WriteAllText(path, RemoveSdk(reader.ReadToEnd()));
        }

        public void Dispose()
        {
            foreach (var (path, content, lastWriteUtc) in Enumerable.Reverse(_originals))
            {
                File.WriteAllBytes(path, content);
                File.SetLastWriteTimeUtc(path, lastWriteUtc);
            }

            _originals.Clear();
        }
    }
}
