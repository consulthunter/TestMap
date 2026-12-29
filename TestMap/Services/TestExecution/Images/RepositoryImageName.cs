using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TestMap.Services.TestExecution.Images;

/// <summary>
/// The name of a repository's image: <c>testmap4/repo/&lt;owner&gt;/&lt;name&gt;:&lt;commit&gt;-&lt;fingerprint&gt;</c>. The fingerprint
/// is of the recipe, so the same commit with another .NET image or another recipe is another image.
/// </summary>
internal static partial class RepositoryImageName
{
    /// <summary>How the name of every repository's image starts.</summary>
    public const string Prefix = DockerNames.ImagePrefix + "repo/";

    private const string UncheckedEnd = "-unchecked";

    public static string Create(string owner, string repository, string commit, string fingerprint)
    {
        if (!FullCommit().IsMatch(commit))
            throw new RepositoryImageException(ImagePhase.Recipe, "The repository has no exact commit to build from.");
        return $"{ForRepository(owner, repository)}:{commit}-{fingerprint}";
    }

    /// <summary>The part that all images of one repository share.</summary>
    public static string ForRepository(string owner, string repository)
    {
        return $"{Prefix}{Part(owner)}/{Part(repository)}";
    }

    /// <summary>Whether TestMap could have given this name to an image that passed its check.</summary>
    public static bool IsKept(string name)
    {
        return KeptName().IsMatch(name);
    }

    public static bool IsUnchecked(string name)
    {
        return name.EndsWith(UncheckedEnd, StringComparison.Ordinal) && IsKept(name[..^UncheckedEnd.Length]);
    }

    /// <summary>The name of a layer with tools on top of an image.</summary>
    internal static string With(string name, ToolLayer layer)
    {
        return $"{name}-{layer.Name}";
    }

    /// <summary>The name of the image that a layer with tools is on, or null for any other name.</summary>
    public static string? UnderLayer(string name)
    {
        return ToolLayer.All
            .Where(x => name.EndsWith("-" + x.Name, StringComparison.Ordinal))
            .Select(x => name[..^(x.Name.Length + 1)])
            .FirstOrDefault(x => IsKept(x) || IsUnchecked(x));
    }

    /// <summary>Whether it is a kept image from before names had a fingerprint. Nothing uses such an image any more.</summary>
    public static bool IsEarlier(string name)
    {
        return EarlierName().IsMatch(name);
    }

    /// <summary>
    /// Whether TestMap gives such names. The labels alone don't say that an image is its own: whatever is built on top
    /// of a repository's image inherits them, and a copy under another name has them too.
    /// </summary>
    public static bool IsOwn(string name)
    {
        return IsKept(name) || IsUnchecked(name) || IsEarlier(name) || UnderLayer(name) != null;
    }

    public static string FingerprintOf(string name)
    {
        return name[(name.LastIndexOf('-') + 1)..];
    }

    /// <summary>The start of the names that images of the same commit have, whatever their recipe.</summary>
    public static string WithoutFingerprint(string name)
    {
        return name[..(name.LastIndexOf('-') + 1)];
    }

    /// <summary>What an image is called until it has passed its check. Nothing else ever uses this name.</summary>
    public static string Unchecked(string name)
    {
        return name + UncheckedEnd;
    }

    /// <summary>
    /// Docker allows less than GitHub does. A name that has to change also gets a piece of its hash, so that two
    /// repositories never share one.
    /// </summary>
    private static string Part(string value)
    {
        var lower = value.ToLowerInvariant();
        if (DockerPart().IsMatch(lower)) return lower;

        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(lower)))[..8];
        var cleaned = NotAllowed().Replace(lower, "-").Trim('-');
        return cleaned.Length == 0 ? hash : $"{cleaned}-{hash}";
    }

    [GeneratedRegex(@"\Atestmap4/repo/[a-z0-9._-]+/[a-z0-9._-]+:[0-9a-f]{40}-[0-9a-f]{12}\z")]
    private static partial Regex KeptName();

    [GeneratedRegex(@"\Atestmap4/repo/[a-z0-9._-]+/[a-z0-9._-]+:[0-9a-f]{40}\z")]
    private static partial Regex EarlierName();

    [GeneratedRegex(@"\A[0-9a-f]{40}\z")]
    private static partial Regex FullCommit();

    [GeneratedRegex(@"\A[a-z0-9]+(?:(?:\.|_|__|-+)[a-z0-9]+)*\z")]
    private static partial Regex DockerPart();

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotAllowed();
}
