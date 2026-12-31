using System.Text.RegularExpressions;
using YamlDotNet.Serialization;

namespace TestMap.Services.TestExecution.Images;

/// <summary>What was collected in a saved image, as it stands in the list under that image.</summary>
public sealed partial record SavedDatabase
{
    /// <summary>From the top of the folder with the databases, with <c>/</c>. Nothing else is in it.</summary>
    public string Folder { get; init; } = string.Empty;

    /// <summary>
    /// The id that the image has here. The database itself names the one that it had where it was collected, and that can be
    /// another one after an import.
    /// </summary>
    public string ImageId { get; init; } = string.Empty;

    /// <summary>Of the database.</summary>
    public string Sha256 { get; init; } = string.Empty;

    /// <summary>With Stryker's reports.</summary>
    public long SizeBytes { get; init; }

    public string SavedAtUtc { get; init; } = string.Empty;

    /// <summary>What it was collected with: <see cref="Rules.CollectionRules.Key"/>.</summary>
    public string CollectedWith { get; init; } = string.Empty;

    /// <summary>Whether the folder is one that TestMap would give. No other one is ever read, written or removed.</summary>
    [YamlIgnore]
    public bool HasSafeFolder => SafeFolder().IsMatch(Folder) && !Folder.StartsWith('.');

    [GeneratedRegex(@"\A[a-z0-9._-]+/[0-9a-f]{12}-[0-9]{8}T[0-9]{6}Z-[0-9a-f]{8}\z")]
    private static partial Regex SafeFolder();
}
