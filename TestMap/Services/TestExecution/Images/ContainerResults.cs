using System.Formats.Tar;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using TestMap.Rules;

namespace TestMap.Services.TestExecution.Images;

/// <summary>Reads what a container wrote. Other people's code ran in there, so nothing in it is trusted.</summary>
internal static class ContainerResults
{
    /// <summary>Where the runner puts the test results, in the project.</summary>
    public const string CoverageFolder = "coverage";

    private const long LargestTotal = 4L * 1024 * 1024 * 1024;
    private const int MostFiles = 100_000;

    /// <summary>
    /// Unpacks the output of <c>docker cp … -</c>. Only plain files inside the folder come out: a link could lead
    /// a later reader to a file of the host.
    /// </summary>
    /// <returns>How many entries were left out.</returns>
    public static int Unpack(Stream archive, string directory)
    {
        var root = Path.GetFullPath(directory) + Path.DirectorySeparatorChar;
        using var reader = new TarReader(archive, leaveOpen: true);
        long total = 0;
        var files = 0;
        var leftOut = 0;
        while (reader.GetNextEntry() is { } entry)
        {
            if (entry.EntryType == TarEntryType.Directory) continue;
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) ||
                Resolve(root, entry.Name) is not { } path)
            {
                leftOut++;
                continue;
            }

            total += entry.Length;
            if (++files > MostFiles || total > LargestTotal)
                throw new InvalidDataException("The container wrote more results than TestMap takes in.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var target = File.Create(path);
            entry.DataStream?.CopyTo(target);
        }

        return leftOut;
    }

    /// <summary>The tests of a TRX file, each named by its assembly, class and name with the arguments.</summary>
    public static IReadOnlyList<FoundTest> ReadTests(string trxPath)
    {
        using var reader = XmlReader.Create(trxPath, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        var document = XDocument.Load(reader);
        var ns = document.Root?.Name.Namespace ?? XNamespace.None;
        var owners = new Dictionary<string, (string Class, string? Method)>(StringComparer.OrdinalIgnoreCase);
        foreach (var test in document.Descendants(ns + "UnitTest"))
        {
            var assembly = ((string?)test.Attribute("storage") ?? string.Empty).Replace('\\', '/');
            var type = (string?)test.Element(ns + "TestMethod")?.Attribute("className");
            var method = TestMethodName.Read(type, (string?)test.Element(ns + "TestMethod")?.Attribute("name"));
            owners[(string?)test.Attribute("id") ?? string.Empty] =
                ($"{assembly} {type}", method == null ? null : $"{assembly} {method}");
        }

        return document.Descendants(ns + "UnitTestResult")
            .Select(result =>
            {
                var owner = owners.GetValueOrDefault((string?)result.Attribute("testId") ?? string.Empty);
                var name = $"{owner.Class} {(string?)result.Attribute("testName")}".Trim();
                return new FoundTest(
                    name, owner.Method ?? name, owner.Method != null, (string?)result.Attribute("outcome") ?? string.Empty);
            })
            .ToList();
    }

    /// <summary>
    /// When the first coverage collector finds nothing, the runner runs all tests again with the next one, and leaves
    /// the results of both. Only the last ones stay, so that one check run counts each test once.
    /// </summary>
    /// <returns>The names of the result files it deleted.</returns>
    public static IReadOnlyList<string> RemoveRepeatedResults(string coverageDirectory, string runId)
    {
        var record = Path.Combine(coverageDirectory, $"collection_{runId}.json");
        if (!File.Exists(record)) return [];

        List<(string Collector, List<string> Files)> attempts;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(record));
            attempts = document.RootElement.GetProperty("providerAttempts").EnumerateArray()
                .Select(attempt => (
                    attempt.GetProperty("collector").GetString() ?? string.Empty,
                    attempt.GetProperty("trxFiles").EnumerateArray()
                        .Select(x => x.GetString()!.Split('/', '\\')[^1]).ToList()))
                .ToList();
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException
                                       or NullReferenceException)
        {
            // Code of the repository can write here too. Then everything counts, as it stands.
            return [];
        }

        var repeated = new List<string>();
        for (var i = 0; i + 1 < attempts.Count; i++)
        {
            // Every solution starts with the same collector, so another one is a second try for the same solution.
            if (attempts[i + 1].Collector == attempts[0].Collector || attempts[i + 1].Files.Count == 0) continue;
            repeated.AddRange(attempts[i].Files);
        }

        var present = Directory.GetFiles(coverageDirectory, "*.trx").Select(Path.GetFileName).ToHashSet();
        repeated = repeated.Where(present.Contains).Distinct().ToList();
        foreach (var name in repeated) File.Delete(Path.Combine(coverageDirectory, name));
        return repeated;
    }

    private static string? Resolve(string root, string name)
    {
        var parts = name.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || name.StartsWith('/') ||
            parts.Any(part => part is "." or ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            return null;

        var path = Path.GetFullPath(Path.Combine(root, Path.Combine(parts)));
        return path.StartsWith(root, StringComparison.Ordinal) ? path : null;
    }
}
